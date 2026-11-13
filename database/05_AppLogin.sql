/* =====================================================================
   05_AppLogin.sql - least-privilege SQL login for the web application.
   The app may ONLY execute stored procedures: it has no SELECT/INSERT/
   UPDATE/DELETE on any table, so even an injection bug could not read
   tables directly. Replace the password before running, and use the
   same value in the ConnectionStrings__ComplaintDb environment variable.
   Run as a sysadmin. (Skip if you connect with Windows authentication.)
   ===================================================================== */
USE master;
GO
IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'complaint_app')
    CREATE LOGIN complaint_app WITH PASSWORD = N'ChangeThis!Str0ngPassword', CHECK_POLICY = ON;   -- << CHANGE ME
GO
USE ComplaintDb;
GO
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'complaint_app')
    CREATE USER complaint_app FOR LOGIN complaint_app WITH DEFAULT_SCHEMA = dbo;
GO
GRANT EXECUTE ON SCHEMA::dbo TO complaint_app;        -- every usp_* procedure (current and future)
GRANT EXECUTE ON TYPE::dbo.IdList TO complaint_app;   -- table-valued parameter used by bulk operations
GO
