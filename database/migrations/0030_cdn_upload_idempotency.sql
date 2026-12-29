IF COL_LENGTH('dbo.CDN_Files','UploadRequestId') IS NULL
    ALTER TABLE dbo.CDN_Files ADD UploadRequestId UNIQUEIDENTIFIER NULL;
GO
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.CDN_Files') AND name='UX_CDN_Files_UploadRequest')
    CREATE UNIQUE INDEX UX_CDN_Files_UploadRequest ON dbo.CDN_Files(Product_ID,Uploaded_By,UploadRequestId) WHERE UploadRequestId IS NOT NULL;
