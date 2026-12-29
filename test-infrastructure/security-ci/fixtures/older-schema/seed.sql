-- SYNTHETIC ACCEPTANCE FIXTURE ONLY. Never a production seed/reconciliation script.
SET IDENTITY_INSERT dbo.UserRoles ON;
INSERT dbo.UserRoles(ID,Name) VALUES(1,'Synthetic registration role');
SET IDENTITY_INSERT dbo.UserRoles OFF;
INSERT dbo.ProductRoles(Id,[Key],Name,Description,CanManageMembers,CanAccessDeliveryControl,CanAccessBilling,SortOrder,IsActive)
VALUES
(1, N'cto', N'CTO', N'Owns product-level technical governance and team administration.', 1, 1, 1, 10, 1),
(2, N'product_owner', N'Product Owner', N'Owns product priorities, backlog and product team membership.', 1, 1, 1, 20, 1),
(3, N'project_manager', N'Project Manager', N'Coordinates delivery, planning and member operations.', 1, 1, 1, 30, 1),
(4, N'business_analyst', N'Business Analyst', N'Tracks requirements, delivery risks and business flow.', 0, 1, 0, 40, 1),
(5, N'software_developer', N'Software Developer', N'Builds and maintains product functionality.', 0, 0, 0, 50, 1),
(6, N'frontend_developer', N'Frontend Developer', N'Builds user-facing product interfaces.', 0, 0, 0, 60, 1),
(7, N'backend_developer', N'Backend Developer', N'Builds APIs, integrations and backend services.', 0, 0, 0, 70, 1),
(8, N'fullstack_developer', N'Fullstack Developer', N'Works across frontend and backend delivery.', 0, 0, 0, 80, 1),
(9, N'qa_engineer', N'QA Engineer', N'Owns product quality and release validation.', 0, 0, 0, 90, 1),
(10, N'ui_ux_designer', N'UI/UX Designer', N'Designs product flows and visual experiences.', 0, 0, 0, 100, 1),
(11, N'devops_engineer', N'DevOps Engineer', N'Owns deployment, environments and delivery infrastructure.', 0, 0, 0, 110, 1),
(12, N'scrum_master', N'Scrum Master', N'Facilitates agile ceremonies and delivery health.', 0, 1, 0, 120, 1),
(13, N'mobile_developer', N'Mobile Developer', N'Builds mobile product experiences.', 0, 0, 0, 130, 1),
(14, N'data_scientist', N'Data Scientist', N'Works on data, analytics and intelligence features.', 0, 0, 0, 140, 1),
(15, N'other', N'Other', N'Product member with a custom or uncategorized responsibility.', 0, 0, 0, 150, 1);
INSERT dbo.Plans(Code,Name,IsActive,PriceMonthlyDecimal,Currency) VALUES(N'free',N'Synthetic Free',1,0,N'TRY');
DECLARE @plan int=(SELECT Id FROM dbo.Plans WHERE Code=N'free');
INSERT dbo.PlanFeatures(PlanId,FeatureKey,IsEnabled,LimitValue) VALUES
(@plan,N'MaxUsers',1,5),(@plan,N'MaxProducts',1,3),(@plan,N'MaxDepartments',1,10),
(@plan,N'StorageMb',1,512),(@plan,N'MaxUploadFileMb',1,10),(@plan,N'Customer_Ticket',1,NULL),(@plan,N'Webhook',1,NULL);
INSERT dbo.Smtp_Settings(Host,Port,Username,Password,Enable_Ssl,From_Email,From_Name,Is_Active,Is_Deleted)
VALUES(N'smtp.example.invalid',587,N'synthetic',N'NOT_A_REAL_CREDENTIAL',1,N'noreply@example.invalid',N'Synthetic',1,0);
INSERT dbo.Department_Categories(Product_ID,Code,Name,Description,Dashboard_Template_Key,Is_System,Is_Active,Sort_Order,Created_By)
VALUES(NULL,N'GENERAL',N'General',N'Synthetic trusted seed',N'general',1,1,10,NULL);
