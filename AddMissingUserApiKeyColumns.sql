-- Add missing columns to UserApiKeys table
ALTER TABLE [UserApiKeys] ADD [Name] nvarchar(max) NOT NULL DEFAULT '';
ALTER TABLE [UserApiKeys] ADD [Environment] nvarchar(max) NULL;
ALTER TABLE [UserApiKeys] ADD [Invalid] bit NOT NULL DEFAULT 0;
