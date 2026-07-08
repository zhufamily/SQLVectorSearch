using FunctSQLVectorSearch.Models;
using Microsoft.Data.SqlClient;
using Microsoft.Data.SqlTypes;
using System.Data;

namespace FunctSQLVectorSearch.SQL;

/// <summary>
/// Azure SQL Server Operations
/// TODO: Convert to SP
/// </summary>
public static class Database
{
    #region Private members
    private static readonly string _databaseConnectionString = Environment.GetEnvironmentVariable("SQLDBConnectionString")!;
    #endregion

    /// <summary>
    /// Get top N documents
    /// </summary>
    /// <param name="vector"></param>
    /// <param name="nTop"></param>
    /// <param name="lowestCosine"></param>
    /// <returns></returns>
    public static async Task<DataTable> GetTop10Documents(SqlVector<float> vector, int nTop = 10, float lowestCosine = 0.5f)
    {
        try
        {
            string query = @$"WITH RankedChunks AS (
                    SELECT 
                        a.DocumentId,
                        a.Title,
                        -- Truncate text to 250 chars and append an ellipsis
                        CASE 
                            WHEN LEN(b.TextChunk) > 250 THEN SUBSTRING(b.TextChunk, 1, 250) + '...'
                            ELSE b.TextChunk 
                        END AS Snippet,
                        1 - VECTOR_DISTANCE('cosine', @QueryVector, b.TextVector) AS SimilarityScore,
                        ROW_NUMBER() OVER (
                            PARTITION BY a.DocumentId 
                            ORDER BY VECTOR_DISTANCE('cosine', @QueryVector, b.TextVector) ASC
                        ) as ChunkRank
                    FROM dbo.Documents a inner join dbo.DocumentSegments b on a.DocumentId = b.DocumentId
                    WHERE (1 - VECTOR_DISTANCE('cosine', @QueryVector, b.TextVector)) >= {lowestCosine}
                )
                SELECT TOP ({nTop})
                    rc.DocumentId,
                    rc.Title,
                    rc.Snippet,
                    rc.SimilarityScore
                FROM RankedChunks rc
                WHERE rc.ChunkRank = 1
                ORDER BY rc.SimilarityScore DESC;";
            
            DataTable dataTable = new DataTable("VectorSearchResults");

            using SqlConnection conn = new SqlConnection(_databaseConnectionString);
            using SqlCommand comm = new SqlCommand(query, conn);
            comm.Parameters.Add(new SqlParameter("@QueryVector", SqlDbType.Vector)
            {
                Value = vector
            });
            using var adapter = new SqlDataAdapter(comm);

            await conn.OpenAsync();
            adapter.Fill(dataTable);
            return dataTable;
        }
        catch (Exception)
        {
            throw;
        }
    }

    /// <summary>
    /// Insert into Text Chunk Table with Vector
    /// </summary>
    /// <param name="documentID"></param>
    /// <param name="vector"></param>
    /// <param name="textChunk"></param>
    /// <returns></returns>
    public static async Task GenerateTextVector(Guid documentID, SqlVector<float> vector, string textChunk)
    {
        try
        {
            const string insert = @"INSERT INTO dbo.DocumentSegments(DocumentID,TextVector,TextChunk) 
                    VALUES(@DocumentID, @Vector, @TextChunk);";

            using SqlConnection conn = new SqlConnection(_databaseConnectionString);
            using SqlCommand comm = new SqlCommand(insert, conn);
            
            comm.Parameters.Add(new SqlParameter("@DocumentID", SqlDbType.UniqueIdentifier)
            {
                Value = documentID
            });

            comm.Parameters.Add(new SqlParameter("@Vector", SqlDbType.Vector)
            {
                Value = vector
            });

            comm.Parameters.Add(new SqlParameter("@TextChunk", SqlDbType.NVarChar, -1)
            {
                Value = textChunk
            });

            await conn.OpenAsync();
            await comm.ExecuteNonQueryAsync();
        }
        catch (Exception)
        {
            throw;
        }
    }

    /// <summary>
    /// Get Original Contents, as well as clean out any existing chunks
    /// </summary>
    /// <param name="documentID"></param>
    /// <returns></returns>
    public static async Task<string?> ReadLongText(Guid documentID)
    {
        try
        {
            const string query = @"SELECT LongText FROM dbo.Documents 
                    WHERE DocumentID = @DocumentID;";

            const string clean = @"DELETE from dbo.DocumentSegments 
                    WHERE DocumentID = @DocumentID;";

            using SqlConnection conn = new SqlConnection(_databaseConnectionString);
            using SqlCommand comm = new SqlCommand(query, conn);
            using SqlCommand commClean = new SqlCommand(clean, conn);

            comm.Parameters.Add(new SqlParameter("@DocumentID", SqlDbType.UniqueIdentifier)
            {
                Value = documentID
            });
            
            commClean.Parameters.Add(new SqlParameter("@DocumentID", SqlDbType.UniqueIdentifier)
            {
                Value = documentID
            });

            await conn.OpenAsync();
            await commClean.ExecuteNonQueryAsync();
            string? longText = (string?) await comm.ExecuteScalarAsync();
            return longText;
        }
        catch (Exception)
        {
            // TODO: maybe we need some local exception handling 
            throw;
        }
    }

    /// <summary>
    /// Set Queued Document Status
    /// </summary>
    /// <param name="document"></param>
    /// <param name="newStatus"></param>
    /// <returns></returns>
    public static async Task SetQueuedDocumentStatus(QueuedDocument document, string newStatus)
    {
        try 
        {
            const string query = @"UPDATE dbo.QueuedDocuments 
                    SET Status = @Status 
                    WHERE QueuedDocumentID = @QueuedDocumentID;";

            using SqlConnection conn = new SqlConnection(_databaseConnectionString);
            using SqlCommand comm = new SqlCommand(query, conn);

            comm.Parameters.Add(new SqlParameter("@Status", SqlDbType.VarChar, 15)
            {
                Value = newStatus
            });

            comm.Parameters.Add(new SqlParameter("@QueuedDocumentID", SqlDbType.UniqueIdentifier)
            {
                Value = document.QueuedDocumentID
            });

            await conn.OpenAsync();
            await comm.ExecuteNonQueryAsync();
        } 
        catch (Exception) 
        {
            // TODO: maybe we need some local exception handling 
            throw; 
        }
    }
}
