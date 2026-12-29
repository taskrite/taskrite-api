-- Synthetic LocalDB overlay. Exact supplied production hashes matched public source CHECKs. No history operations.
ALTER TABLE dbo.[BillingPayments] WITH CHECK ADD CONSTRAINT [CK_BillingPayments_Amount] CHECK ([Amount]>=(0));
ALTER TABLE dbo.[BillingPayments] WITH CHECK ADD CONSTRAINT [CK_BillingPayments_Status] CHECK ([Status]='refunded' OR [Status]='failed' OR [Status]='pending' OR [Status]='paid');
ALTER TABLE dbo.[BillingProfiles] WITH CHECK ADD CONSTRAINT [CK_BillingProfiles_BillingType] CHECK ([BillingType]=N'business' OR [BillingType]=N'individual');
ALTER TABLE dbo.[BillingProfiles] WITH CHECK ADD CONSTRAINT [CK_BillingProfiles_BusinessEntityType] CHECK ([BusinessEntityType] IS NULL OR ([BusinessEntityType]=N'legal_entity' OR [BusinessEntityType]=N'real_person'));
ALTER TABLE dbo.[BillingProfiles] WITH CHECK ADD CONSTRAINT [CK_BillingProfiles_TaxNumberType] CHECK ([TaxNumberType] IS NULL OR ([TaxNumberType]=N'vkn' OR [TaxNumberType]=N'tckn'));
ALTER TABLE dbo.[CartItems] WITH CHECK ADD CONSTRAINT [CK_CartItems_BillingInterval] CHECK ([BillingInterval]=N'yearly' OR [BillingInterval]=N'monthly');
ALTER TABLE dbo.[CartItems] WITH CHECK ADD CONSTRAINT [CK_CartItems_Quantity] CHECK ([Quantity]>(0));
ALTER TABLE dbo.[CheckoutSessions] WITH CHECK ADD CONSTRAINT [CK_CheckoutSessions_Status] CHECK ([Status]=N'cancelled' OR [Status]=N'ordered' OR [Status]=N'expired' OR [Status]=N'open');
ALTER TABLE dbo.[Orders] WITH CHECK ADD CONSTRAINT [CK_Orders_Status] CHECK ([Status]=N'expired' OR [Status]=N'cancelled' OR [Status]=N'paid' OR [Status]=N'payment_prepared' OR [Status]=N'pending_payment' OR [Status]=N'draft');
ALTER TABLE dbo.[PlanPrices] WITH CHECK ADD CONSTRAINT [CK_PlanPrices_Amount] CHECK ([Amount]>=(0));
ALTER TABLE dbo.[Distributed_Rate_Limit_Counters] WITH CHECK ADD CONSTRAINT [CK_Distributed_Rate_Limit_Counters_CounterValue] CHECK ([CounterValue]>=(0));
ALTER TABLE dbo.[EmailDeliveryAttempts] WITH CHECK ADD CONSTRAINT [CK_EmailDeliveryAttempts_State] CHECK ([State]='failed' OR [State]='sent' OR [State]='sending' OR [State]='queued' OR [State]='pending');
ALTER TABLE dbo.[User_Availability_Preferences] WITH CHECK ADD CONSTRAINT [CK_User_Availability_Preferences_Preference] CHECK ([Preference]=N'Busy' OR [Preference]=N'Away' OR [Preference]=N'Online');
