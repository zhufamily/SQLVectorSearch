using FunctSQLVectorSearch.Vector;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FunctSQLVectorSearch;

/// <summary>
/// 
/// </summary>
public class HostStartupHandler : IHostedService
{
    #region Private members
    private readonly NomicEmbeddingService _embeddingService;
    private readonly ILogger _logger;
    #endregion

    /// <summary>
    /// 
    /// </summary>
    /// <param name="embeddingService"></param>
    /// <param name="loggerFactory"></param>
    public HostStartupHandler(NomicEmbeddingService embeddingService, ILoggerFactory loggerFactory)
    {
        _embeddingService = embeddingService;
        _logger = loggerFactory.CreateLogger<HostStartupHandler>();
    }

    /// <summary>
    /// 
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _embeddingService.InitializeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, ex.Message);
        }
    }

    /// <summary>
    /// 
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
