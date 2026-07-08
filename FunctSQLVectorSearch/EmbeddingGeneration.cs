using FunctSQLVectorSearch.Models;
using FunctSQLVectorSearch.SQL;
using FunctSQLVectorSearch.Vector;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Extensions.Sql;
using Microsoft.Data.SqlTypes;
using Microsoft.Extensions.Logging;

namespace FunctSQLVectorSearch;

/// <summary>
/// Azure function to generate Text Embedding or Vector
/// </summary>
public class EmbeddingGeneration
{
    #region Private members
    private readonly ILogger _logger;
    private readonly NomicEmbeddingService _nomicEmbeddingService;
    #endregion

    /// <summary>
    /// Public constructor
    /// </summary>
    /// <param name="loggerFactory"></param>
    /// <param name="nomicEmbeddingService"></param>
    public EmbeddingGeneration(ILoggerFactory loggerFactory, NomicEmbeddingService nomicEmbeddingService  )
    {
        _logger = loggerFactory.CreateLogger<EmbeddingGeneration>();
        _nomicEmbeddingService = nomicEmbeddingService;
    }

    /// <summary>
    /// Generate text chunks with vector when a new document or an update to an existing document
    /// </summary>
    /// <param name="changes"></param>
    /// <param name="context"></param>
    /// <returns></returns>
    // Visit https://aka.ms/sqltrigger to learn how to use this trigger binding
    [Function("Tokernize")]
    public async Task Tokernize(
        [SqlTrigger("[dbo].[QueuedDocuments]", "SQLDBConnectionString")] IReadOnlyList<SqlChange<QueuedDocument>> changes,
            FunctionContext context)
    {
        var parallelOptions = new ParallelOptions
        {
            // Restrict maximum concurrent executions to exactly 8
            MaxDegreeOfParallelism = 8,
            CancellationToken = context.CancellationToken
        };

        // Process chunks in parallel asynchronously
        await Parallel.ForEachAsync(changes, parallelOptions, async (change, cancellationToken) =>
        {
            // Only process newly added queue items
            if (change.Operation == SqlChangeOperation.Insert)
            {
                var queuedDoc = change.Item;

                // Not queued for processing just exit
                if (queuedDoc.Status != "Queued")
                {
                    return;
                }

                try
                {
                    _logger.LogInformation("Processing Document ID: {DocId} on Thread Task: {TaskId}",
                        queuedDoc.DocumentID, Task.CurrentId);

                    // 1. set to processing
                    _ = Database.SetQueuedDocumentStatus(queuedDoc, "Processing");
                    // 2. read longtext and clean any existing text chunks
                    string? longText = await Database.ReadLongText(queuedDoc.DocumentID);
                    if (longText == null)
                    {
                        _logger.LogWarning($"Processing Document ID: {queuedDoc.DocumentID} has not text input");
                        return;
                    }
                    // 3. local model generate chunks -- ~1500 words each with ~500 overlapping
                    List<string> chunks = await _nomicEmbeddingService.ChunkText(longText);
                    if (chunks == null || chunks.Count <= 0)
                    {
                        _logger.LogWarning($"Processing Document ID: {queuedDoc.DocumentID} has not chunks generated");
                        return;
                    }
                    // 4. calc vector / text embedding and save to text chunk table
                    foreach (string chunk in chunks) 
                    {
                        SqlVector<float> sqlVector = await _nomicEmbeddingService.GenerateSqlVector(chunk);
                        await Database.GenerateTextVector(queuedDoc.DocumentID, sqlVector, chunk);
                    }
                    // 5. set to processed
                    _ = Database.SetQueuedDocumentStatus(queuedDoc, "Processed");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to process vector mapping for Document ID: {DocId}", queuedDoc.DocumentID);
                }    
            }
        });
    }
}
