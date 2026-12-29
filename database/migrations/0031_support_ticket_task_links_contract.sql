-- Runtime contract already used by ticket conversion and detail queries.
-- One ticket can produce several tasks. POST conversion deliberately remains non-idempotent.
-- Never infer historical links from editable tags or history text.
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    IF OBJECT_ID(N'dbo.SupportTicketTaskLinks') IS NOT NULL AND OBJECT_ID(N'dbo.SupportTicketTaskLinks', N'U') IS NULL
        THROW 50310, 'SupportTicketTaskLinks must be a user table; manual schema review is required.', 1;
    IF OBJECT_ID(N'dbo.SupportTicketTaskLinks', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.SupportTicketTaskLinks
        (
            ProductId INT NOT NULL,
            TicketId INT NOT NULL,
            TaskId INT NOT NULL,
            CreatedAt DATETIME2(7) NOT NULL,
            CreatedBy INT NOT NULL,
            IsDeleted BIT NOT NULL,
            CONSTRAINT PK_SupportTicketTaskLinks PRIMARY KEY (ProductId, TicketId, TaskId)
        );
    END;
    IF EXISTS (
        SELECT 1 FROM (VALUES ('ProductId', 'int'), ('TicketId','int'), ('TaskId','int'),
            ('CreatedAt','datetime'), ('CreatedBy','int'), ('IsDeleted','bit')) expected(Name,Kind)
        LEFT JOIN sys.columns c ON c.object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks') AND c.name=expected.Name
        LEFT JOIN sys.types t ON t.user_type_id=c.user_type_id
        WHERE c.column_id IS NULL OR c.is_nullable=1 OR c.is_computed=1 OR
            (expected.Kind='datetime' AND t.name NOT IN ('datetime','datetime2')) OR
            (expected.Kind<>'datetime' AND t.name<>expected.Kind))
        THROW 50311, 'Incompatible SupportTicketTaskLinks columns; no existing schema or data was changed.', 1;
    IF EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks')
        AND c.name NOT IN ('ProductId','TicketId','TaskId','CreatedAt','CreatedBy','IsDeleted')
        AND c.is_nullable=0 AND c.is_identity=0 AND c.is_computed=0 AND c.default_object_id=0)
        THROW 50315, 'Additional required conversion columns are incompatible with current INSERT; manual review is required.', 1;
    IF EXISTS (SELECT 1 FROM dbo.SupportTicketTaskLinks l
        LEFT JOIN dbo.Products p ON p.ID=l.ProductId
        LEFT JOIN dbo.Support_Tickets st ON st.ID=l.TicketId AND st.Product_ID=l.ProductId
        LEFT JOIN dbo.Tasks t ON t.Id=l.TaskId AND t.ProductId=l.ProductId
        LEFT JOIN dbo.Users u ON u.ID=l.CreatedBy
        WHERE p.ID IS NULL OR st.ID IS NULL OR t.Id IS NULL OR u.ID IS NULL)
        THROW 50312, 'Orphan or cross-product conversion links require manual review; existing rows were preserved.', 1;
    IF EXISTS (SELECT 1 FROM dbo.SupportTicketTaskLinks GROUP BY ProductId,TicketId,TaskId HAVING COUNT_BIG(*)>1)
        THROW 50313, 'Duplicate conversion links require manual review; existing rows were preserved.', 1;
    IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks') AND (delete_referential_action<>0 OR update_referential_action<>0))
        THROW 50314, 'Existing cascading conversion foreign keys require manual review.', 1;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks') AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0
        AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=3
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND c.name='ProductId')
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=2 AND c.name='TicketId')
        AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=3 AND c.name='TaskId'))
    BEGIN
        IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks') AND name='UX_SupportTicketTaskLinks_Identity')
            THROW 50316, 'Existing conversion identity index is incompatible; manual review is required.', 1;
        CREATE UNIQUE INDEX UX_SupportTicketTaskLinks_Identity ON dbo.SupportTicketTaskLinks(ProductId,TicketId,TaskId);
    END;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks') AND name='IX_SupportTicketTaskLinks_Ticket')
        CREATE INDEX IX_SupportTicketTaskLinks_Ticket ON dbo.SupportTicketTaskLinks(ProductId,TicketId,IsDeleted,CreatedAt DESC) INCLUDE(TaskId);
    IF EXISTS (SELECT 1 FROM (VALUES
        ('FK_SupportTicketTaskLinks_Product','ProductId','dbo.Products','ID'),
        ('FK_SupportTicketTaskLinks_Ticket','TicketId','dbo.Support_Tickets','ID'),
        ('FK_SupportTicketTaskLinks_Task','TaskId','dbo.Tasks','Id'),
        ('FK_SupportTicketTaskLinks_Creator','CreatedBy','dbo.Users','ID')) expected(Name,ParentColumn,Target,TargetColumn)
        JOIN sys.foreign_keys f ON f.name=expected.Name AND f.parent_object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks')
        WHERE f.is_disabled=1 OR f.is_not_trusted=1 OR f.referenced_object_id<>OBJECT_ID(expected.Target) OR
        (SELECT COUNT(*) FROM sys.foreign_key_columns k WHERE k.constraint_object_id=f.object_id)<>1 OR
        NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns k
            WHERE k.constraint_object_id=f.object_id AND COL_NAME(k.parent_object_id,k.parent_column_id)=expected.ParentColumn
                AND COL_NAME(k.referenced_object_id,k.referenced_column_id)=expected.TargetColumn))
        THROW 50317, 'Existing conversion foreign key is incompatible; manual review is required.', 1;
    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_SupportTicketTaskLinks_Product' AND parent_object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks'))
        ALTER TABLE dbo.SupportTicketTaskLinks WITH CHECK ADD CONSTRAINT FK_SupportTicketTaskLinks_Product FOREIGN KEY(ProductId) REFERENCES dbo.Products(ID);
    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_SupportTicketTaskLinks_Ticket' AND parent_object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks'))
        ALTER TABLE dbo.SupportTicketTaskLinks WITH CHECK ADD CONSTRAINT FK_SupportTicketTaskLinks_Ticket FOREIGN KEY(TicketId) REFERENCES dbo.Support_Tickets(ID);
    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_SupportTicketTaskLinks_Task' AND parent_object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks'))
        ALTER TABLE dbo.SupportTicketTaskLinks WITH CHECK ADD CONSTRAINT FK_SupportTicketTaskLinks_Task FOREIGN KEY(TaskId) REFERENCES dbo.Tasks(Id);
    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_SupportTicketTaskLinks_Creator' AND parent_object_id=OBJECT_ID(N'dbo.SupportTicketTaskLinks'))
        ALTER TABLE dbo.SupportTicketTaskLinks WITH CHECK ADD CONSTRAINT FK_SupportTicketTaskLinks_Creator FOREIGN KEY(CreatedBy) REFERENCES dbo.Users(ID);
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
