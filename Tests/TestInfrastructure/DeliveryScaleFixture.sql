-- Dedicated synthetic query contract. Only used in a signed, newly created child DB.
CREATE TABLE ProductColumns(Id int PRIMARY KEY,ProductId int,ColumnLabel nvarchar(100),ColumnName nvarchar(100),Status nvarchar(50));
CREATE TABLE Principals(ID int PRIMARY KEY,User_ID int,Principal_Type varchar(10) DEFAULT 'USER');
CREATE TABLE User_Profiles(ID int IDENTITY PRIMARY KEY,User_ID int,Name nvarchar(100),Surname nvarchar(100),AvatarUrl nvarchar(1000));
CREATE TABLE Users(ID int PRIMARY KEY,Is_Active bit DEFAULT 1,Is_Delete bit DEFAULT 0);
CREATE TABLE Departments(ID int PRIMARY KEY,Product_ID int,Name nvarchar(100),Is_Deleted bit DEFAULT 0);
CREATE TABLE Tasks(Id int PRIMARY KEY,ProductId int,Title nvarchar(200),Priority nvarchar(30),DueDate datetime2,
 ProductColumnId int,AssigneeId int NULL,AssigneePrincipalId int NULL,Assignee nvarchar(100) NULL,IsDeleted bit,CreatedAt datetime2,UpdatedAt datetime2,UpdatedBy int);
CREATE TABLE Task_History(Task_ID int,Created_At datetime2,Action_Type nvarchar(100),Actor_User_ID int);
CREATE TABLE TaskComments(TaskId int,Principal_ID int,CreatedAt datetime2,IsDeleted bit);
CREATE TABLE Support_Tickets(ID int PRIMARY KEY,Product_ID int,Title nvarchar(200),Priority nvarchar(30),Status nvarchar(50),
 Created_At datetime2,Updated_At datetime2,From_Department int,To_Department int,Assigned_To int NULL,Created_By int NULL,Is_Deleted bit,EmailMailboxId int NULL);
CREATE TABLE Support_Ticket_Responses(ID int IDENTITY PRIMARY KEY,Ticket_ID int,Content nvarchar(max),Is_Deleted bit,Created_By int,Created_At datetime2);
CREATE TABLE Support_Ticket_History(Ticket_ID int,Created_At datetime2,Action_Type nvarchar(100),Actor_User_ID int,Field_Changed nvarchar(100),New_Value nvarchar(100),Actor_Department nvarchar(100));
CREATE TABLE Products(ID int PRIMARY KEY,Manager_User_ID int,Owner_User_ID int,Status bit DEFAULT 1,Deleted_At datetime2(0) NULL);
CREATE TABLE Product_Users(Product_ID int,User_ID int,Role nvarchar(50),RoleId int,IS_DELETED bit,Status bit DEFAULT 1);
CREATE TABLE ProductRoles(Id int PRIMARY KEY,Name nvarchar(50),CanManageMembers bit,[Key] nvarchar(50),IsActive bit DEFAULT 1);
CREATE TABLE Product_User_Permissions(Product_ID int,User_ID int,Can_Access_Delivery_Control bit);
CREATE TABLE Department_Users(Department_ID int,User_ID int,Is_Deleted bit);
CREATE TABLE DeliveryFollowups(Id int IDENTITY PRIMARY KEY,ProductId int,WorkType nvarchar(10),WorkId int,RequestedByUserId int,RequestedToUserId int,RequestedAt datetimeoffset,Status nvarchar(30));
CREATE TABLE DeliveryFollowupEvents(Id int IDENTITY PRIMARY KEY,FollowupId int,Kind nvarchar(30),ActorUserId int,CreatedAt datetimeoffset);
CREATE TABLE AccountUsers(AccountId int,UserId int,IsDeleted bit,Status bit DEFAULT 1,Role nvarchar(20) DEFAULT 'member');
CREATE TABLE Accounts(Id int PRIMARY KEY,OwnerUserId int,IsDeleted bit DEFAULT 0,Status nvarchar(30) DEFAULT 'active');
GO
CREATE VIEW Support_Tickets_Interactive AS SELECT * FROM dbo.Support_Tickets WHERE EmailMailboxId IS NULL WITH CHECK OPTION;
