-- Additive: users who follow an interactive support ticket to be notified about replies and status changes.
-- Following never grants access. Every read and notification re-checks the follower against
-- InteractiveTicketAuthorization.VisiblePredicate, so losing access silently stops delivery.
SET XACT_ABORT ON;
GO
IF OBJECT_ID(N'dbo.Support_Ticket_Followers', N'U') IS NULL
BEGIN
 CREATE TABLE dbo.Support_Ticket_Followers(
  Ticket_ID int NOT NULL,
  User_ID int NOT NULL,
  Product_ID int NOT NULL,
  Created_At datetime2(7) NOT NULL CONSTRAINT DF_Support_Ticket_Followers_Created_At DEFAULT(SYSUTCDATETIME()),
  CONSTRAINT PK_Support_Ticket_Followers PRIMARY KEY CLUSTERED(Ticket_ID, User_ID),
  CONSTRAINT CK_Support_Ticket_Followers_Scope CHECK(Ticket_ID > 0 AND User_ID > 0 AND Product_ID > 0)
 );
 -- "Requests I follow" lookups and cleanup by user.
 CREATE INDEX IX_Support_Ticket_Followers_User ON dbo.Support_Ticket_Followers(User_ID, Product_ID);
END
GO
