using FunctSQLVectorSearch.SQL;
using FunctSQLVectorSearch.Vector;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Data.SqlTypes;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using System.Data;

namespace FunctSQLVectorSearch;

/// <summary>
/// Azure function search against existing Vector
/// </summary>
public class EmbeddingSearch
{
    #region Private members
    private readonly ILogger<EmbeddingSearch> _logger;
    private readonly NomicEmbeddingService _nomicEmbeddingService;
    #endregion

    /// <summary>
    /// Public constructor
    /// </summary>
    /// <param name="logger"></param>
    /// <param name="nomicEmbeddingService"></param>
    public EmbeddingSearch(ILogger<EmbeddingSearch> logger, NomicEmbeddingService nomicEmbeddingService)
    {
        _logger = logger;
        _nomicEmbeddingService = nomicEmbeddingService;
    }

    /// <summary>
    /// Get top 10 documents (not chunks) for the search words -- max 255 characters
    /// TODO: allow switch between pull back documents vs chunks, 
    /// also configurable for top n result with lowest cosine threshold 
    /// </summary>
    /// <param name="req"></param>
    /// <returns></returns>
    [Function("GetTop10Documents")]
    public async Task<IActionResult> GetTop10Documents([HttpTrigger(AuthorizationLevel.Function, "get")] HttpRequest req)
    {
        _logger.LogInformation("C# HTTP trigger function processed a request.");

        string? query = req.Query["queryText"];

        if (string.IsNullOrEmpty(query) || query.Length > 255)
        {
            return new BadRequestObjectResult(new
            {
                error = "QueryText length must between 1 to 255 characters"
            });
        }

        SqlVector<float> vector = await _nomicEmbeddingService.GenerateSqlVector(query);
        DataTable dt = await Database.GetTop10Documents(vector);
        // cannot retun dt even though it is serializble, must conduct a manual conversion here
        string jsonResult = JsonConvert.SerializeObject(dt);
        return new ContentResult
        {
            Content = jsonResult,
            ContentType = "application/json",
            StatusCode = 200 // OK
        };
    }

    /// <summary>
    /// Calculate Vector for Short phrase on the fly -- max 255 characters
    /// </summary>
    /// <param name="req"></param>
    /// <returns></returns>
    [Function("GenerateVector")]
    public async Task<IActionResult> GenerateVector([HttpTrigger(AuthorizationLevel.Function, "get")] HttpRequest req)
    {
        _logger.LogInformation("C# HTTP trigger function processed a request.");

        string? query = req.Query["queryText"];

        if(string.IsNullOrEmpty(query) || query.Length > 255) 
        {
            return new BadRequestObjectResult(new
            {
                error = "QueryText length must between 1 to 255 characters"
            });
        }

        SqlVector<float> vector = await _nomicEmbeddingService.GenerateSqlVector(query);
        return new OkObjectResult(vector.Memory.ToArray());
    }
}
