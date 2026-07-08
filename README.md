<h1>FunctSQLVectorSearch</h1>
This is a proof of concept with a (very) simple demo for vector search inside Azure SQL Server.  
Recently, MS has added vector search into SQL Server, which is pretty cool.
Now, it is possible to combine vector search with transactional data without leaving SQL Server.
<h2>Set up</h2>
<ol>
<li>Create a SQL Database inside Azure, with script provided under SQL\Database.sql.</li>
<li>Go to https://huggingface.co/nomic-ai/nomic-embed-text-v1.5/tree/main and download tokenizer.json, tokenizer_config.json
and onnx\model.onnx put all them under folder EmbeddingModel (overwrite any existing files)</li>
<li>Open file local.settings.json replace "SQLDBConnectionString": "YOUR_SQL_SERVER_CONNECTION_STRING" with your connection string</li>
</ol>
<h2>Run and Test</h2>
Now, the Azure function is ready to run, and some brief test can be done running locally.
<ol>
<li>Insert some long text documents into the dbo.Documents table.</li>
<li>Query dbo.DocumentSegments table to make sure there are entries DocumentID is NOT equal to empty Guid value (all 0s).</li>
<li>Invoke the HTTP endpoint with a proper queryText to get top 10 documents in terms of vector distance.</li>
</ol>
<h2>Explanation of the Pipeline</h2>
Here are two main parts of the pipeline.  One is to chunk the large text into optimize size for vector search, and generate vector for the text chunk.
The other is to generate the vector for search string and calculate its distance from the vector saved in previous step.
<h3>Chunk and Vector Generation</h3>
There are two main approches a) using a local model as in the demo project and b) using a proprietary endpoint such as Azure Open AI.
In SQL Server, the main driven force is performance and speed for transactional purpose, so local model will give provide far better performance without worry about service level limits and token costs.
In addition, the open-source model has far better visiblity and maintainability than proprietary ones.
Of course, technical a proprietary endpoint can work out in the same fashion.
<h3>Query Text Embedding and Search</h3>
Query text has to go through the very same way of vectorization process as text chunks,
after that a vector distance calculaion will be applied, in this case cosine or the angle between search query vector and text chunk vector,
finally, pull back the top 10 documents satify the shrehold with highest relevance ranking.
<h2>Observations and Futher thinking</h2>
<p>
This is defintely an emgerging technology, therefore codes are using preview features for SQL Server and nuget packages from MS.
</p>
<p>
Vector search is NOR a replacement for full text search, NOR will it always give better results than full text search.
In the past year, especially recent six months, "grep" plus search agent has taken a very large market share from vector search and RAG is a clear proof for that.
Therefore, it needs business justifications whether a system is better off with keyword search or text match (can be both exact and fuzzy),
or with more sementic oriented vector search or RAG.
</p>
<p>
As of writing SQL Server is still missing the very last piece for RAG, meaning by after the retrieval of chunks or documents,
sending all highly related stuff to ChatPGT (or similar LLM models) for a final processing, then give a human friendly answer.
This is most suitable for knowledge base search and know-how, if purely for retrieval purpose, it is not required.
</p>
<p>
Meanwhile MS has invested heavily in PostGreSQL with not only vector search capabilites but also RAG algorithm such as "BM25".  
Plase check out Azure HorizonDB which is a MS variant of PostGreSQL with very heavily emphysis on vector search and RAG.  
The goal is to combine OLAP with OLTP into one technology with one tool in one place!
</p>
<h2>License</h2>
This is free software with absolutely no warranty, use at your own risk. 

