-- ============================================================================
-- SYSTEM CONFIGURATION
-- Ensure preview features are enabled for native Vector Support (SQL Server 2025)
-- ============================================================================
ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = ON;
GO

-- ============================================================================
-- 1. CLEANUP / RESET SCRIPT (Order matters due to Foreign Keys)
-- ============================================================================
IF EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_DocumentSegments_TextVector' AND object_id = OBJECT_ID('dbo.DocumentSegments'))
    DROP INDEX IX_DocumentSegments_TextVector ON dbo.DocumentSegments;
GO

DROP TABLE IF EXISTS dbo.DocumentSegments;
DROP TABLE IF EXISTS dbo.QueuedDocuments;
DROP TABLE IF EXISTS dbo.Documents;
GO

-- ============================================================================
-- 2. TABLE CREATION
-- ============================================================================

-- Core Documents Table
CREATE TABLE dbo.Documents (
    DocumentId UNIQUEIDENTIFIER CONSTRAINT DF_Documents_DocumentId DEFAULT NEWID(),
    LongText NVARCHAR(MAX) NULL,
    Title NVARCHAR(255) NULL,
    CONSTRAINT PK_Documents_DocumentId PRIMARY KEY CLUSTERED (DocumentId)
);
GO

-- Processing Queue Table
CREATE TABLE dbo.QueuedDocuments (
    QueuedDocumentID UNIQUEIDENTIFIER CONSTRAINT DF_QueuedDocuments_QueuedDocumentID DEFAULT NEWID(),
    DocumentID UNIQUEIDENTIFIER NOT NULL,
    Status VARCHAR(15) CONSTRAINT DF_QueuedDocuments_Status DEFAULT 'Queued' NOT NULL,

    CONSTRAINT PK_QueuedDocuments_QueuedDocumentID PRIMARY KEY CLUSTERED (QueuedDocumentID),
    CONSTRAINT FK_QueuedDocuments_Documents_DocumentID FOREIGN KEY (DocumentID) 
        REFERENCES dbo.Documents (DocumentId) ON DELETE CASCADE,
        
    CONSTRAINT CK_QueuedDocuments_Status CHECK (Status IN ('Queued', 'Processing', 'Processed'))
);
GO

-- Vector Chunks / Segments Table (Optimized for Nomic v1.5 768-D Embeddings)
CREATE TABLE dbo.DocumentSegments (
    DocumentSegmentId UNIQUEIDENTIFIER CONSTRAINT DF_DocumentSegments_DocumentSegmentId DEFAULT NEWID(),
    DocumentID UNIQUEIDENTIFIER NOT NULL,
    TextVector VECTOR(768) NOT NULL,
    TextChunk NVARCHAR(MAX) NULL,
    CONSTRAINT PK_DocumentSegments_DocumentSegmentId PRIMARY KEY CLUSTERED (DocumentSegmentId),
    CONSTRAINT FK_DocumentSegments_Documents_DocumentID FOREIGN KEY (DocumentID) 
        REFERENCES dbo.Documents (DocumentId) ON DELETE CASCADE
);
GO

-- ============================================================================
-- 3. RELATIONAL & PERFORMANCE INDEXES
-- ============================================================================

-- Queue optimization indexes
CREATE NONCLUSTERED INDEX IX_QueuedDocuments_DocumentID 
ON dbo.QueuedDocuments (DocumentID);

CREATE NONCLUSTERED INDEX IX_QueuedDocuments_Status 
ON dbo.QueuedDocuments (Status);
GO

-- Segment tracking foreign key index
CREATE NONCLUSTERED INDEX IX_DocumentSegments_DocumentID 
ON dbo.DocumentSegments (DocumentID);
GO

-- ============================================================================
-- 4. AUTOMATED PIPELINE TRIGGER
-- Handles ingestion queuing for both brand-new inserts and text modifications
-- ============================================================================
CREATE TRIGGER dbo.TR_Documents_AfterUpdate_QueueDocument
ON dbo.Documents
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    -- Case A: Handle INSERT operations (New documents that already contain text)
    IF NOT EXISTS (SELECT 1 FROM DELETED)
    BEGIN
        INSERT INTO dbo.QueuedDocuments (DocumentID, Status)
        SELECT 
            i.DocumentId,
            'Queued'
        FROM INSERTED i
        WHERE i.LongText IS NOT NULL;
    END
    -- Case B: Handle UPDATE operations (Existing text mutations)
    ELSE
    BEGIN
        INSERT INTO dbo.QueuedDocuments (DocumentID, Status)
        SELECT 
            i.DocumentId,
            'Queued'
        FROM INSERTED i
        INNER JOIN DELETED d ON i.DocumentId = d.DocumentId
        WHERE 
            (i.LongText <> d.LongText)
            OR (d.LongText IS NULL AND i.LongText IS NOT NULL)
            OR (d.LongText IS NOT NULL AND i.LongText IS NULL);
    END
END;
GO

-- ============================================================================
-- 5. SEEDING & VECTOR INDEX COMPILATION
-- DiskANN requires >= 100 rows with data variance to compile without internal error
-- ============================================================================

-- Step 5a: Create parent row template
INSERT INTO dbo.Documents (DocumentId, LongText)
VALUES ('00000000-0000-0000-0000-000000000000', N'System placeholder record for vector index compilation.');

-- Step 5b: Loop pass to establish structural geometric variance across 100 entries
DECLARE @i INT = 1;
DECLARE @BaseJson NVARCHAR(MAX);
DECLARE @DynamicVector VECTOR(768);

WHILE @i <= 100
BEGIN
    -- 1 (Dynamic element) + 766 (Zero items) + 1 (Final element) = Exactly 768 elements
    SET @BaseJson = '[' + CAST((@i * 0.01) AS VARCHAR(10)) + ',' + REPLICATE('0.0,', 766) + '0.0]';
    SET @DynamicVector = CAST(@BaseJson AS VECTOR(768));

    INSERT INTO dbo.DocumentSegments (DocumentID, TextVector)
    VALUES ('00000000-0000-0000-0000-000000000000', @DynamicVector);

    SET @i = @i + 1;
END;
GO

-- Step 5c: Compile high-performance Approximate Nearest Neighbor (ANN) index
CREATE VECTOR INDEX IX_DocumentSegments_TextVector
ON dbo.DocumentSegments (TextVector)
WITH (
    METRIC = 'cosine',
    TYPE = 'DiskANN'
);
GO

-- ============================================================================
-- 6. Track chnages
-- ============================================================================

-- Step 6.a Enable Change Tracking on the entire database 
-- (Change retention period can be adjusted, 2 days is standard)
ALTER DATABASE CURRENT 
SET CHANGE_TRACKING = ON  
(CHANGE_RETENTION = 2 DAYS, AUTO_CLEANUP = ON);
GO

-- Step 6.b Enable Change Tracking explicitly on your queue table
ALTER TABLE dbo.QueuedDocuments  
ENABLE CHANGE_TRACKING  
WITH (TRACK_COLUMNS_UPDATED = ON);
GO