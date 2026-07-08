using Microsoft.Data.SqlTypes; // Required for high-performance native SqlVector<T>
using Microsoft.ML.OnnxRuntime;
using Microsoft.SemanticKernel.Text;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FunctSQLVectorSearch.Vector;

/// <summary>
/// Text embedding / Vector Operations
/// Thread-safe Singleton service that manages Nomic v1.5 text chunking 
/// and ONNX model tensor processing. Optimized with a deferred initialization pattern.
/// </summary>
public sealed class NomicEmbeddingService : IDisposable
{
    #region Private members
    private InferenceSession? _session;
    private Dictionary<string, int>? _vocabulary;
    private int _isInitialized = 0; // Thread-safe state flag
    private static readonly object _locker = new object();
    private bool _isDisposed = false;

    private static readonly string _wwwrootPath = Path.Combine(AppContext.BaseDirectory);
    private static readonly string _tokenizerJsonPath = Path.Combine(_wwwrootPath, "EmbeddingModel", "tokenizer.json");
    private static readonly string _modelOnnxPath = Path.Combine(_wwwrootPath, "EmbeddingModel", "model.onnx");
    private const string UnknownToken = "[UNK]";
    private const long ClsTokenId = 101;
    private const long SepTokenId = 102;
    #endregion

    /// <summary>
    /// Ultra-slim public constructor. Performs zero I/O or heavy allocations.
    /// </summary>
    public NomicEmbeddingService()
    {
    }

    /// <summary>
    /// Explicit async initialization method to load vocabulary and compile the ONNX engine graph.
    /// Thread-safe and designed to be called once at application startup.
    /// </summary>
    public async Task InitializeAsync()
    {
        // Quick check to avoid acquiring the lock if already initialized
        if (_isInitialized != 0)
            return;

        lock(_locker)
        {
            try
            {
                if (_isInitialized != 0) return; // Double-checked locking pattern

                if (!File.Exists(_tokenizerJsonPath))
                    throw new FileNotFoundException($"Nomic tokenizer configuration missing at: {_tokenizerJsonPath}");

                if (!File.Exists(_modelOnnxPath))
                    throw new FileNotFoundException($"Nomic ONNX model file missing at: {_modelOnnxPath}");

                // 1. Load and compile WordPiece vocabulary mapping array asynchronously
                var jsonContent = File.ReadAllTextAsync(_tokenizerJsonPath).GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(jsonContent);
                var vocabElement = doc.RootElement.GetProperty("model").GetProperty("vocab");

                _vocabulary = JsonSerializer.Deserialize<Dictionary<string, int>>(vocabElement.GetRawText())
                              ?? throw new InvalidDataException("Failed to decode Tokenizer vocabulary structure.");

                // 2. Configure internal ONNX runtime optimizations
                var sessionOptions = new SessionOptions
                {
                    ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                    IntraOpNumThreads = 1,
                    InterOpNumThreads = 4
                };

                // Allocate long-lived unmanaged C++ graph footprint
                _session = new InferenceSession(_modelOnnxPath, sessionOptions);

                // Mark initialization as completely finished
                _isInitialized = 1;
            }
            catch (Exception)
            {
                throw;
            }
        }
    }

    private async Task EnsureInitialized()
    {
        if (_isInitialized == 0)
        {
            await InitializeAsync();
        }
    }

    #region --- SECTION 1: Precise Semantic Kernel Token Counting ---
    /// <summary>
    /// Generate text chunks with token limits
    /// </summary>
    /// <param name="largeText"></param>
    /// <param name="maxTokensPerLine"></param>
    /// <param name="maxTokensPerParagraph"></param>
    /// <param name="overlapTokens"></param>
    /// <returns></returns>
    public async Task<List<string>> ChunkText(string largeText, int maxTokensPerLine = 500, int maxTokensPerParagraph = 2000, int overlapTokens = 665)
    {
        await EnsureInitialized();

        if (string.IsNullOrWhiteSpace(largeText)) return new List<string>();

        #pragma warning disable SKEXP0050 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
        List<string> lines = TextChunker.SplitPlainTextLines(
            largeText,
            maxTokensPerLine,
            tokenCounter: text => CountTokens(text).GetAwaiter().GetResult()
        );

        // Step 2: Combine structural lines into overlapping paragraph blocks matching your target thresholds
        List<string> structuralChunks = TextChunker.SplitPlainTextParagraphs(
            lines,
            maxTokensPerParagraph,
            overlapTokens: overlapTokens,
            tokenCounter: text => CountTokens(text).GetAwaiter().GetResult()
        );
        #pragma warning restore SKEXP0050 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.

        return structuralChunks;
    }

    /// <summary>
    /// Get token counts for Text
    /// </summary>
    /// <param name="text"></param>
    /// <returns></returns>
    public async Task<int> CountTokens(string text)
    {
        await EnsureInitialized();
        if (string.IsNullOrWhiteSpace(text)) return 0;

        var words = Regex.Matches(text, @"\w+|[^\w\s]")
                         .Cast<Match>()
                         .Select(m => m.Value);

        int totalTokens = 0;
        foreach (var word in words)
        {
            totalTokens += GetWordPieceTokens(word.ToLowerInvariant()).Count;
        }
        return totalTokens;
    }

    private List<long> GetWordPieceTokens(string word)
    {
        var tokenIds = new List<long>();
        int start = 0;

        while (start < word.Length)
        {
            int end = word.Length;
            bool found = false;

            while (start < end)
            {
                string substr = word.Substring(start, end - start);
                if (start > 0) substr = "##" + substr;

                if (_vocabulary!.TryGetValue(substr, out int id))
                {
                    tokenIds.Add(id);
                    found = true;
                    break;
                }
                end--;
            }

            if (!found)
            {
                if (_vocabulary!.TryGetValue(UnknownToken, out int unkId))
                    tokenIds.Add(unkId);
                break;
            }

            start = end;
        }

        return tokenIds;
    }

    #endregion

    #region --- SECTION 2: Vector Matrix Extraction Inference Loop ---
    /// <summary>
    /// Calculate SqlVector -- any array of float numbers
    /// </summary>
    /// <param name="textChunk"></param>
    /// <returns></returns>
    public async Task<SqlVector<float>> GenerateSqlVector(string textChunk)
    {
        await EnsureInitialized();
        float[] rawEmbeddings = GenerateEmbeddingArray(textChunk);
        return new SqlVector<float>(rawEmbeddings);
    }

    private float[] GenerateEmbeddingArray(string textChunk)
    {
        var words = Regex.Matches(textChunk, @"\w+|[^\w\s]")
                         .Cast<Match>()
                         .Select(m => m.Value);

        var inputIdsList = new List<long> { ClsTokenId };
        foreach (var word in words)
        {
            inputIdsList.AddRange(GetWordPieceTokens(word.ToLowerInvariant()));
        }
        inputIdsList.Add(SepTokenId);

        int sequenceLength = inputIdsList.Count;

        // FIX 1: Materialize arrays explicitly into variables so they remain pinned in memory
        long[] inputIdsArray = inputIdsList.ToArray();
        long[] attentionMaskArray = Enumerable.Repeat(1L, sequenceLength).ToArray();
        long[] tokenTypeIdsArray = Enumerable.Repeat(0L, sequenceLength).ToArray(); // FIX 2: Added token types

        long[] tensorShape = { 1L, (long)sequenceLength };

        // Bind values safely using direct memory pinning allocations
        using var inputIdsOrt = OrtValue.CreateTensorValueFromMemory(inputIdsArray, tensorShape);
        using var attentionMaskOrt = OrtValue.CreateTensorValueFromMemory(attentionMaskArray, tensorShape);
        using var tokenTypeIdsOrt = OrtValue.CreateTensorValueFromMemory(tokenTypeIdsArray, tensorShape);

        var inputs = new Dictionary<string, OrtValue>
        {
            { "input_ids", inputIdsOrt },
            { "attention_mask", attentionMaskOrt },
            { "token_type_ids", tokenTypeIdsOrt } // Safely handles BERT tracking signatures
        };

        using var runOptions = new RunOptions();

        try
        {
            // Execute target inference loop pass
            using var outputs = _session!.Run(runOptions, inputs, _session.OutputNames);

            // Extract output tensor elements cleanly
            var outputTensorSpan = outputs[0].GetTensorDataAsSpan<float>();

            // Pass array directly to your pooling strategy safely
            float[] pooledVector = ApplyMeanPooling(outputTensorSpan, sequenceLength, 768);

            return NormalizeVector(pooledVector);
        }
        catch (OnnxRuntimeException ex)
        {
            // Catches structural mismatch signature parameters directly from native code
            throw new InvalidOperationException($"ONNX Runtime Execution Pipeline Failed: {ex.Message}", ex);
        }
    }

    private float[] ApplyMeanPooling(ReadOnlySpan<float> hiddenStates, int sequenceLength, int dimensions)
    {
        float[] meanVector = new float[dimensions];
        for (int d = 0; d < dimensions; d++)
        {
            float sum = 0f;
            for (int s = 0; s < sequenceLength; s++)
            {
                int flattenedIndex = (s * dimensions) + d;
                sum += hiddenStates[flattenedIndex];
            }
            meanVector[d] = sum / sequenceLength;
        }
        return meanVector;
    }

    private float[] NormalizeVector(float[] vector)
    {
        float sumOfSquares = 0f;
        for (int i = 0; i < vector.Length; i++)
        {
            sumOfSquares += vector[i] * vector[i];
        }

        float norm = MathF.Sqrt(sumOfSquares);
        if (norm > 0)
        {
            for (int i = 0; i < vector.Length; i++)
            {
                vector[i] /= norm;
            }
        }
        return vector;
    }

    #endregion

    /// <summary>
    /// Dispose
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);        
    }

    private void Dispose(bool disposing)
    {
        // In case _isDisposed is 0, atomically set it to 1.
        // Enter the branch only if the original value is 0.
        if (_isDisposed)
            return;

        if (disposing)
        {
            _session?.Dispose();
            _isDisposed = true; ;
        }
    }
}
