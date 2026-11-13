/* =====================================================================
   02_StoredProcedures.sql  -  every data access path used by the app.
   Idempotent (CREATE OR ALTER). Business-rule violations use THROW with
   error numbers 50001-50005, which the app maps to BusinessRuleException:
     50001 invalid workflow transition     50002 note required
     50003 not found                       50004 invalid argument / state
     50005 conflict
   ===================================================================== */
USE ComplaintDb;
GO

/* ============================ AUDIT ============================ */
CREATE OR ALTER PROCEDURE dbo.usp_Audit_Log
    @UserId int = NULL, @Action varchar(50), @EntityType varchar(30) = NULL,
    @EntityId varchar(50) = NULL, @Details nvarchar(1000) = NULL, @IpAddress varchar(45) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    INSERT dbo.AuditLog (UserId, Action, EntityType, EntityId, Details, IpAddress)
    VALUES (@UserId, @Action, @EntityType, @EntityId, @Details, @IpAddress);
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Audit_Search
    @Action varchar(50) = NULL, @UserId int = NULL, @FromDate datetime2(0) = NULL, @ToDate datetime2(0) = NULL,
    @Page int = 1, @PageSize int = 50
AS
BEGIN
    SET NOCOUNT ON;
    SELECT a.AuditId, a.UserId, UserName = u.DisplayName, a.Action, a.EntityType, a.EntityId, a.Details, a.IpAddress, a.CreatedAt,
           TotalCount = COUNT(*) OVER ()
    FROM dbo.AuditLog a LEFT JOIN dbo.Users u ON u.UserId = a.UserId
    WHERE (@Action IS NULL OR a.Action = @Action) AND (@UserId IS NULL OR a.UserId = @UserId)
      AND (@FromDate IS NULL OR a.CreatedAt >= @FromDate) AND (@ToDate IS NULL OR a.CreatedAt < @ToDate)
    ORDER BY a.AuditId DESC
    OFFSET (@Page - 1) * @PageSize ROWS FETCH NEXT @PageSize ROWS ONLY
    OPTION (RECOMPILE);
END
GO

/* ============================ LOOKUPS ============================ */
CREATE OR ALTER PROCEDURE dbo.usp_Role_List AS BEGIN SET NOCOUNT ON; SELECT RoleId, Name FROM dbo.Roles ORDER BY RoleId; END
GO
CREATE OR ALTER PROCEDURE dbo.usp_Team_List AS BEGIN SET NOCOUNT ON; SELECT TeamId, Name, IsEscalationTeam, IsDefaultTeam FROM dbo.Teams ORDER BY Name; END
GO
CREATE OR ALTER PROCEDURE dbo.usp_Category_List @IncludeInactive bit = 0
AS BEGIN SET NOCOUNT ON; SELECT CategoryId, Name, Description, IsActive FROM dbo.Categories WHERE @IncludeInactive = 1 OR IsActive = 1 ORDER BY Name; END
GO
CREATE OR ALTER PROCEDURE dbo.usp_Category_Upsert
    @CategoryId int = NULL, @Name nvarchar(80), @Description nvarchar(300) = NULL, @IsActive bit = 1, @ActorUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    IF @CategoryId IS NULL
    BEGIN
        IF EXISTS (SELECT 1 FROM dbo.Categories WHERE Name = @Name) THROW 50005, 'A category with this name already exists.', 1;
        INSERT dbo.Categories (Name, Description, IsActive) VALUES (@Name, @Description, @IsActive);
        SET @CategoryId = SCOPE_IDENTITY();
    END
    ELSE
    BEGIN
        UPDATE dbo.Categories SET Name = @Name, Description = @Description, IsActive = @IsActive WHERE CategoryId = @CategoryId;
        IF @@ROWCOUNT = 0 THROW 50003, 'Category not found.', 1;
    END
    DECLARE @id varchar(50) = CAST(@CategoryId AS varchar(50));
    EXEC dbo.usp_Audit_Log @ActorUserId, 'CategoryUpsert', 'Category', @id, @Name;
END
GO
CREATE OR ALTER PROCEDURE dbo.usp_RoutingRule_List
AS
BEGIN
    SET NOCOUNT ON;
    SELECT r.RuleId, r.CategoryId, CategoryName = c.Name, r.MinPriority, r.TeamId, TeamName = t.Name, r.SlaHours, r.IsActive
    FROM dbo.RoutingRules r JOIN dbo.Teams t ON t.TeamId = r.TeamId LEFT JOIN dbo.Categories c ON c.CategoryId = r.CategoryId
    ORDER BY r.RuleId;
END
GO
CREATE OR ALTER PROCEDURE dbo.usp_RoutingRule_Upsert
    @RuleId int = NULL, @CategoryId int = NULL, @MinPriority tinyint, @TeamId int, @SlaHours int, @IsActive bit = 1, @ActorUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    IF @RuleId IS NULL
    BEGIN
        INSERT dbo.RoutingRules (CategoryId, MinPriority, TeamId, SlaHours, IsActive) VALUES (@CategoryId, @MinPriority, @TeamId, @SlaHours, @IsActive);
        SET @RuleId = SCOPE_IDENTITY();
    END
    ELSE
    BEGIN
        UPDATE dbo.RoutingRules SET CategoryId = @CategoryId, MinPriority = @MinPriority, TeamId = @TeamId, SlaHours = @SlaHours, IsActive = @IsActive WHERE RuleId = @RuleId;
        IF @@ROWCOUNT = 0 THROW 50003, 'Routing rule not found.', 1;
    END
    DECLARE @id varchar(50) = CAST(@RuleId AS varchar(50));
    EXEC dbo.usp_Audit_Log @ActorUserId, 'RoutingRuleUpsert', 'RoutingRule', @id;
END
GO
CREATE OR ALTER PROCEDURE dbo.usp_RoutingRule_Delete @RuleId int, @ActorUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON;
    DELETE dbo.RoutingRules WHERE RuleId = @RuleId;
    DECLARE @id varchar(50) = CAST(@RuleId AS varchar(50));
    EXEC dbo.usp_Audit_Log @ActorUserId, 'RoutingRuleDelete', 'RoutingRule', @id;
END
GO
CREATE OR ALTER PROCEDURE dbo.usp_Workflow_GetTransitions
AS BEGIN SET NOCOUNT ON; SELECT FromStatus, ToStatus, RequiresNote FROM dbo.WorkflowTransitions ORDER BY FromStatus, ToStatus; END
GO

/* ============================ USERS ============================ */
CREATE OR ALTER PROCEDURE dbo.usp_User_GetForLogin @Username nvarchar(60)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT u.UserId, u.Username, u.Email, u.DisplayName, u.PasswordHash, RoleName = r.Name, u.TeamId, u.IsActive, u.LockoutUntil
    FROM dbo.Users u JOIN dbo.Roles r ON r.RoleId = u.RoleId WHERE u.Username = @Username;
END
GO
CREATE OR ALTER PROCEDURE dbo.usp_User_RecordLogin @UserId int, @Success bit, @IpAddress varchar(45) = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @id varchar(50) = CAST(@UserId AS varchar(50));
    IF @Success = 1
    BEGIN
        UPDATE dbo.Users SET FailedLoginCount = 0, LockoutUntil = NULL, LastLoginAt = SYSUTCDATETIME() WHERE UserId = @UserId;
        EXEC dbo.usp_Audit_Log @UserId, 'LoginSuccess', 'User', @id, NULL, @IpAddress;
    END
    ELSE
    BEGIN
        -- Lock the account for 15 minutes after 5 consecutive failures. All right-hand sides use pre-update values.
        UPDATE dbo.Users
        SET LockoutUntil     = CASE WHEN FailedLoginCount + 1 >= 5 THEN DATEADD(MINUTE, 15, SYSUTCDATETIME()) ELSE LockoutUntil END,
            FailedLoginCount = CASE WHEN FailedLoginCount + 1 >= 5 THEN 0 ELSE FailedLoginCount + 1 END
        WHERE UserId = @UserId;
        EXEC dbo.usp_Audit_Log @UserId, 'LoginFailed', 'User', @id, NULL, @IpAddress;
    END
END
GO
CREATE OR ALTER PROCEDURE dbo.usp_User_List @Search nvarchar(100) = NULL, @TeamId int = NULL, @OnlyActive bit = 0, @OnlyAssignable bit = 0
AS
BEGIN
    SET NOCOUNT ON;
    SELECT u.UserId, u.Username, u.Email, u.DisplayName, u.RoleId, RoleName = r.Name, u.TeamId, TeamName = t.Name, u.IsActive, u.LastLoginAt, u.CreatedAt
    FROM dbo.Users u JOIN dbo.Roles r ON r.RoleId = u.RoleId LEFT JOIN dbo.Teams t ON t.TeamId = u.TeamId
    WHERE (@Search IS NULL OR u.DisplayName LIKE '%' + @Search + '%' OR u.Username LIKE '%' + @Search + '%' OR u.Email LIKE '%' + @Search + '%')
      AND (@TeamId IS NULL OR u.TeamId = @TeamId)
      AND (@OnlyActive = 0 OR u.IsActive = 1)
      AND (@OnlyAssignable = 0 OR (u.IsActive = 1))
    ORDER BY u.DisplayName;
END
GO
CREATE OR ALTER PROCEDURE dbo.usp_User_GetById @UserId int
AS
BEGIN
    SET NOCOUNT ON;
    SELECT u.UserId, u.Username, u.Email, u.DisplayName, u.RoleId, RoleName = r.Name, u.TeamId, TeamName = t.Name, u.IsActive, u.LastLoginAt, u.CreatedAt
    FROM dbo.Users u JOIN dbo.Roles r ON r.RoleId = u.RoleId LEFT JOIN dbo.Teams t ON t.TeamId = u.TeamId WHERE u.UserId = @UserId;
END
GO
CREATE OR ALTER PROCEDURE dbo.usp_User_Create
    @Username nvarchar(60), @Email nvarchar(256), @DisplayName nvarchar(120), @PasswordHash nvarchar(300),
    @RoleId int, @TeamId int = NULL, @ActorUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    IF EXISTS (SELECT 1 FROM dbo.Users WHERE Username = @Username OR Email = @Email) THROW 50005, 'Username or email already exists.', 1;
    INSERT dbo.Users (Username, Email, DisplayName, PasswordHash, RoleId, TeamId) VALUES (@Username, @Email, @DisplayName, @PasswordHash, @RoleId, @TeamId);
    DECLARE @newId int = SCOPE_IDENTITY(), @idText varchar(50);
    SET @idText = CAST(@newId AS varchar(50));
    EXEC dbo.usp_Audit_Log @ActorUserId, 'UserCreated', 'User', @idText, @Username;
    SELECT @newId AS UserId;
END
GO
CREATE OR ALTER PROCEDURE dbo.usp_User_Update
    @UserId int, @Email nvarchar(256), @DisplayName nvarchar(120), @RoleId int, @TeamId int = NULL, @IsActive bit,
    @PasswordHash nvarchar(300) = NULL,        -- NULL = keep current password
    @ActorUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.Users WHERE UserId = @UserId) THROW 50003, 'User not found.', 1;
    IF EXISTS (SELECT 1 FROM dbo.Users WHERE Email = @Email AND UserId <> @UserId) THROW 50005, 'Email already in use.', 1;
    DECLARE @adminRole int = (SELECT RoleId FROM dbo.Roles WHERE Name = 'Admin');
    -- Never allow the last active administrator to be demoted or deactivated.
    IF EXISTS (SELECT 1 FROM dbo.Users WHERE UserId = @UserId AND RoleId = @adminRole AND IsActive = 1)
       AND (@RoleId <> @adminRole OR @IsActive = 0)
       AND NOT EXISTS (SELECT 1 FROM dbo.Users WHERE RoleId = @adminRole AND IsActive = 1 AND UserId <> @UserId)
        THROW 50005, 'At least one active administrator is required.', 1;

    UPDATE dbo.Users
    SET Email = @Email, DisplayName = @DisplayName, RoleId = @RoleId, TeamId = @TeamId, IsActive = @IsActive,
        PasswordHash = COALESCE(@PasswordHash, PasswordHash),
        FailedLoginCount = CASE WHEN @PasswordHash IS NOT NULL THEN 0 ELSE FailedLoginCount END,
        LockoutUntil     = CASE WHEN @PasswordHash IS NOT NULL THEN NULL ELSE LockoutUntil END
    WHERE UserId = @UserId;
    DECLARE @idText varchar(50) = CAST(@UserId AS varchar(50)),
            @detail nvarchar(200) = CONCAT('role=', @RoleId, ' active=', @IsActive, CASE WHEN @PasswordHash IS NULL THEN '' ELSE ' passwordReset' END);
    EXEC dbo.usp_Audit_Log @ActorUserId, 'UserUpdated', 'User', @idText, @detail;
END
GO

/* ============================ COMPLAINTS ============================ */
CREATE OR ALTER PROCEDURE dbo.usp_Complaint_Create
    @CustomerName nvarchar(120), @CustomerEmail nvarchar(256), @CustomerPhone nvarchar(40) = NULL,
    @Subject nvarchar(200), @Description nvarchar(4000), @Channel varchar(20) = 'Web',
    @CategoryId int = NULL, @Priority tinyint = 2, @CreatedByUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    IF @Channel NOT IN ('Web','Email','Phone','Chat') THROW 50004, 'Invalid channel.', 1;
    IF @Priority NOT BETWEEN 1 AND 4 THROW 50004, 'Invalid priority.', 1;
    IF @CategoryId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Categories WHERE CategoryId = @CategoryId AND IsActive = 1)
        THROW 50004, 'Unknown or inactive category.', 1;

    DECLARE @n int = NEXT VALUE FOR dbo.TrackingSeq;
    DECLARE @tracking varchar(20) = CONCAT('CMP-', @n), @id int;
    DECLARE @now datetime2(0) = SYSUTCDATETIME();

    BEGIN TRAN;
        INSERT dbo.Complaints (TrackingNumber, CustomerName, CustomerEmail, CustomerPhone, Subject, Description, Channel,
                               CategoryId, CategorySource, Priority, SlaDueAt, CreatedAt, UpdatedAt)
        VALUES (@tracking, @CustomerName, @CustomerEmail, @CustomerPhone, @Subject, @Description, @Channel,
                @CategoryId, CASE WHEN @CategoryId IS NULL THEN NULL ELSE 'Manual' END, @Priority,
                DATEADD(HOUR, 72, @now), @now, @now);   -- 72h default SLA until routing assigns a specific one
        SET @id = SCOPE_IDENTITY();
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, ToStatus, Detail, ActorUserId) VALUES (@id, 'Created', 'New', CONCAT('Received via ', @Channel), @CreatedByUserId);
        -- The customer's original message is the first entry in the communication history.
        INSERT dbo.Communications (ComplaintId, Direction, Channel, Body, AuthorUserId) VALUES (@id, 'Inbound', @Channel, @Description, NULL);
    COMMIT;
    SELECT @id AS ComplaintId, @tracking AS TrackingNumber;
END
GO

/* Shared projection used by the single-complaint lookups. */
CREATE OR ALTER PROCEDURE dbo.usp_Complaint_GetById @ComplaintId int
AS
BEGIN
    SET NOCOUNT ON;
    SELECT c.ComplaintId, c.TrackingNumber, c.CustomerName, c.CustomerEmail, c.CustomerPhone, c.Subject, c.Description, c.Channel,
           c.CategoryId, CategoryName = cat.Name, c.CategorySource, c.Priority, c.Sentiment, c.SentimentScore, c.Status,
           c.AssignedTeamId, TeamName = t.Name, c.AssignedUserId, AssignedUserName = u.DisplayName, c.EscalationLevel, c.SlaDueAt,
           IsOverdue = CAST(CASE WHEN c.SlaDueAt < SYSUTCDATETIME() AND c.Status NOT IN ('Resolved','Closed') THEN 1 ELSE 0 END AS bit),
           c.ResolutionSummary, c.ResolutionOutcome, c.SatisfactionRating, c.SatisfactionComment,
           c.CreatedAt, c.UpdatedAt, c.ResolvedAt, c.ClosedAt
    FROM dbo.Complaints c
    LEFT JOIN dbo.Categories cat ON cat.CategoryId = c.CategoryId
    LEFT JOIN dbo.Teams t ON t.TeamId = c.AssignedTeamId
    LEFT JOIN dbo.Users u ON u.UserId = c.AssignedUserId
    WHERE c.ComplaintId = @ComplaintId AND c.IsDeleted = 0;
END
GO

/* Customer self-service lookup: tracking number AND e-mail must both match. */
CREATE OR ALTER PROCEDURE dbo.usp_Complaint_GetByTracking @TrackingNumber varchar(20), @Email nvarchar(256)
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @id int = (SELECT ComplaintId FROM dbo.Complaints WHERE TrackingNumber = @TrackingNumber AND CustomerEmail = @Email AND IsDeleted = 0);
    IF @id IS NOT NULL EXEC dbo.usp_Complaint_GetById @id;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Complaint_Search
    @Search nvarchar(200) = NULL, @Status varchar(20) = NULL, @OpenOnly bit = 0, @Priority tinyint = NULL,
    @CategoryId int = NULL, @TeamId int = NULL, @AssignedUserId int = NULL, @Unassigned bit = 0,
    @Sentiment varchar(10) = NULL, @FromDate datetime2(0) = NULL, @ToDate datetime2(0) = NULL, @OnlyOverdue bit = 0,
    @SortBy varchar(20) = 'CreatedAt', @SortDir varchar(4) = 'DESC', @Page int = 1, @PageSize int = 25
AS
BEGIN
    SET NOCOUNT ON;
    IF @Page < 1 SET @Page = 1;
    IF @PageSize < 1 SET @PageSize = 25;
    IF @PageSize > 5000 SET @PageSize = 5000;
    -- Escape LIKE wildcards so user input is matched literally.
    DECLARE @like nvarchar(420) = CASE WHEN @Search IS NULL THEN NULL
        ELSE '%' + REPLACE(REPLACE(REPLACE(@Search, '[', '[[]'), '%', '[%]'), '_', '[_]') + '%' END;

    SELECT c.ComplaintId, c.TrackingNumber, c.CustomerName, c.CustomerEmail, c.Subject, c.Status, c.Priority, c.Sentiment,
           c.CategoryId, CategoryName = cat.Name, TeamName = t.Name, c.AssignedUserId, AssignedUserName = u.DisplayName,
           c.EscalationLevel, c.SlaDueAt,
           IsOverdue = CAST(CASE WHEN c.SlaDueAt < SYSUTCDATETIME() AND c.Status NOT IN ('Resolved','Closed') THEN 1 ELSE 0 END AS bit),
           c.CreatedAt, c.ResolvedAt, c.SatisfactionRating,
           TotalCount = COUNT(*) OVER ()
    FROM dbo.Complaints c
    LEFT JOIN dbo.Categories cat ON cat.CategoryId = c.CategoryId
    LEFT JOIN dbo.Teams t ON t.TeamId = c.AssignedTeamId
    LEFT JOIN dbo.Users u ON u.UserId = c.AssignedUserId
    WHERE c.IsDeleted = 0
      AND (@like IS NULL OR c.Subject LIKE @like OR c.TrackingNumber LIKE @like OR c.CustomerName LIKE @like
                         OR c.CustomerEmail LIKE @like OR c.Description LIKE @like)
      AND (@Status IS NULL OR c.Status = @Status)
      AND (@OpenOnly = 0 OR c.Status NOT IN ('Resolved','Closed'))
      AND (@Priority IS NULL OR c.Priority = @Priority)
      AND (@CategoryId IS NULL OR c.CategoryId = @CategoryId)
      AND (@TeamId IS NULL OR c.AssignedTeamId = @TeamId)
      AND (@AssignedUserId IS NULL OR c.AssignedUserId = @AssignedUserId)
      AND (@Unassigned = 0 OR c.AssignedUserId IS NULL)
      AND (@Sentiment IS NULL OR c.Sentiment = @Sentiment)
      AND (@FromDate IS NULL OR c.CreatedAt >= @FromDate)
      AND (@ToDate IS NULL OR c.CreatedAt < @ToDate)
      AND (@OnlyOverdue = 0 OR (c.SlaDueAt < SYSUTCDATETIME() AND c.Status NOT IN ('Resolved','Closed')))
    -- Whitelisted sorting without dynamic SQL: each CASE yields NULL unless it is the requested sort.
    ORDER BY
        CASE WHEN @SortBy = 'CreatedAt' AND @SortDir = 'ASC'  THEN c.CreatedAt END ASC,
        CASE WHEN @SortBy = 'CreatedAt' AND @SortDir <> 'ASC' THEN c.CreatedAt END DESC,
        CASE WHEN @SortBy = 'Priority'  AND @SortDir = 'ASC'  THEN c.Priority END ASC,
        CASE WHEN @SortBy = 'Priority'  AND @SortDir <> 'ASC' THEN c.Priority END DESC,
        CASE WHEN @SortBy = 'SlaDueAt'  AND @SortDir = 'ASC'  THEN c.SlaDueAt END ASC,
        CASE WHEN @SortBy = 'SlaDueAt'  AND @SortDir <> 'ASC' THEN c.SlaDueAt END DESC,
        CASE WHEN @SortBy = 'Status'    AND @SortDir = 'ASC'  THEN c.Status END ASC,
        CASE WHEN @SortBy = 'Status'    AND @SortDir <> 'ASC' THEN c.Status END DESC,
        c.ComplaintId DESC
    OFFSET (@Page - 1) * @PageSize ROWS FETCH NEXT @PageSize ROWS ONLY
    OPTION (RECOMPILE);   -- optional-filter pattern: let the optimizer see the actual values
END
GO

/* Manual edit. NULL parameters keep the current value. Records CategorySource = Manual when category changes. */
CREATE OR ALTER PROCEDURE dbo.usp_Complaint_Update
    @ComplaintId int, @Subject nvarchar(200) = NULL, @Description nvarchar(4000) = NULL,
    @CategoryId int = NULL, @Priority tinyint = NULL, @ActorUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    IF @Priority IS NOT NULL AND @Priority NOT BETWEEN 1 AND 4 THROW 50004, 'Invalid priority.', 1;
    IF @CategoryId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Categories WHERE CategoryId = @CategoryId AND IsActive = 1) THROW 50004, 'Unknown or inactive category.', 1;
    BEGIN TRAN;
        UPDATE dbo.Complaints
        SET Subject = COALESCE(@Subject, Subject), Description = COALESCE(@Description, Description),
            CategorySource = CASE WHEN @CategoryId IS NOT NULL AND ISNULL(CategoryId, -1) <> @CategoryId THEN 'Manual' ELSE CategorySource END,
            CategoryId = COALESCE(@CategoryId, CategoryId), Priority = COALESCE(@Priority, Priority), UpdatedAt = SYSUTCDATETIME()
        WHERE ComplaintId = @ComplaintId AND IsDeleted = 0;
        IF @@ROWCOUNT = 0 THROW 50003, 'Complaint not found.', 1;
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, Detail, ActorUserId)
        VALUES (@ComplaintId, 'Updated', CONCAT('category=', ISNULL(CAST(@CategoryId AS varchar(10)), '-'), ' priority=', ISNULL(CAST(@Priority AS varchar(10)), '-')), @ActorUserId);
    COMMIT;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Complaint_Delete @ComplaintId int, @ActorUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.Complaints SET IsDeleted = 1, UpdatedAt = SYSUTCDATETIME() WHERE ComplaintId = @ComplaintId AND IsDeleted = 0;
    IF @@ROWCOUNT = 0 THROW 50003, 'Complaint not found.', 1;
    DECLARE @id varchar(50) = CAST(@ComplaintId AS varchar(50));
    EXEC dbo.usp_Audit_Log @ActorUserId, 'ComplaintDeleted', 'Complaint', @id;
END
GO

/* Applies an approved AI analysis (category, sentiment, priority). */
CREATE OR ALTER PROCEDURE dbo.usp_Complaint_ApplyAnalysis
    @ComplaintId int, @CategoryId int, @Priority tinyint, @Sentiment varchar(10), @SentimentScore decimal(4,3) = NULL,
    @ActorUserId int = NULL, @SuggestionId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    BEGIN TRAN;
        UPDATE dbo.Complaints
        SET CategoryId = @CategoryId, CategorySource = 'AI', Priority = @Priority, Sentiment = @Sentiment,
            SentimentScore = @SentimentScore, UpdatedAt = SYSUTCDATETIME()
        WHERE ComplaintId = @ComplaintId AND IsDeleted = 0;
        IF @@ROWCOUNT = 0 THROW 50003, 'Complaint not found.', 1;
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, Detail, ActorUserId)
        VALUES (@ComplaintId, 'AiAnalysisApplied', CONCAT('suggestion=', @SuggestionId, ' category=', @CategoryId, ' priority=', @Priority, ' sentiment=', @Sentiment), @ActorUserId);
    COMMIT;
END
GO

/* Sets team + SLA from a routing decision. A New complaint becomes Triaged. Does not touch the assignee. */
CREATE OR ALTER PROCEDURE dbo.usp_Complaint_Route
    @ComplaintId int, @TeamId int, @SlaHours int, @RuleId int = NULL, @ActorUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @from varchar(20);
    BEGIN TRAN;
        SELECT @from = Status FROM dbo.Complaints WITH (UPDLOCK, ROWLOCK) WHERE ComplaintId = @ComplaintId AND IsDeleted = 0;
        IF @from IS NULL THROW 50003, 'Complaint not found.', 1;
        UPDATE dbo.Complaints
        SET AssignedTeamId = @TeamId, SlaDueAt = DATEADD(HOUR, @SlaHours, SYSUTCDATETIME()),
            Status = CASE WHEN Status = 'New' THEN 'Triaged' ELSE Status END, UpdatedAt = SYSUTCDATETIME()
        WHERE ComplaintId = @ComplaintId;
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, FromStatus, ToStatus, Detail, ActorUserId)
        VALUES (@ComplaintId, 'Routed', @from, CASE WHEN @from = 'New' THEN 'Triaged' ELSE @from END,
                CONCAT('team=', @TeamId, ' sla=', @SlaHours, 'h rule=', ISNULL(CAST(@RuleId AS varchar(10)), 'default')), @ActorUserId);
    COMMIT;
END
GO

/* Generic status change. Assign / Resolve / Escalate have their own procedures because they carry extra data. */
CREATE OR ALTER PROCEDURE dbo.usp_Complaint_Transition
    @ComplaintId int, @ToStatus varchar(20), @ActorUserId int = NULL, @Note nvarchar(1000) = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    IF @ToStatus IN ('Assigned','Resolved','Escalated') THROW 50004, 'Use the dedicated assign / resolve / escalate operation for this status.', 1;
    DECLARE @from varchar(20), @requiresNote bit, @msg nvarchar(200);
    BEGIN TRAN;
        SELECT @from = Status FROM dbo.Complaints WITH (UPDLOCK, ROWLOCK) WHERE ComplaintId = @ComplaintId AND IsDeleted = 0;
        IF @from IS NULL THROW 50003, 'Complaint not found.', 1;
        SELECT @requiresNote = RequiresNote FROM dbo.WorkflowTransitions WHERE FromStatus = @from AND ToStatus = @ToStatus;
        IF @requiresNote IS NULL
        BEGIN
            SET @msg = CONCAT('Transition ', @from, ' -> ', @ToStatus, ' is not allowed.');
            THROW 50001, @msg, 1;
        END
        IF @requiresNote = 1 AND (@Note IS NULL OR LTRIM(RTRIM(@Note)) = '') THROW 50002, 'A note is required for this transition.', 1;
        UPDATE dbo.Complaints
        SET Status = @ToStatus, UpdatedAt = SYSUTCDATETIME(),
            ClosedAt = CASE WHEN @ToStatus = 'Closed' THEN SYSUTCDATETIME() ELSE ClosedAt END,
            ResolvedAt = CASE WHEN @from = 'Resolved' AND @ToStatus <> 'Closed' THEN NULL ELSE ResolvedAt END   -- reopening clears resolution time
        WHERE ComplaintId = @ComplaintId;
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, FromStatus, ToStatus, Detail, ActorUserId)
        VALUES (@ComplaintId, 'StatusChanged', @from, @ToStatus, @Note, @ActorUserId);
    COMMIT;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Complaint_Assign @ComplaintId int, @AssignedUserId int, @ActorUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @from varchar(20), @to varchar(20), @userTeam int;
    IF NOT EXISTS (SELECT 1 FROM dbo.Users WHERE UserId = @AssignedUserId AND IsActive = 1) THROW 50004, 'Assignee does not exist or is inactive.', 1;
    SELECT @userTeam = TeamId FROM dbo.Users WHERE UserId = @AssignedUserId;
    BEGIN TRAN;
        SELECT @from = Status FROM dbo.Complaints WITH (UPDLOCK, ROWLOCK) WHERE ComplaintId = @ComplaintId AND IsDeleted = 0;
        IF @from IS NULL THROW 50003, 'Complaint not found.', 1;
        IF @from NOT IN ('New','Triaged','Escalated','Assigned','InProgress','PendingCustomer') THROW 50001, 'A resolved or closed complaint cannot be assigned.', 1;
        -- Unstarted work becomes Assigned; work already under way keeps its status and just changes owner.
        SET @to = CASE WHEN @from IN ('New','Triaged','Escalated') THEN 'Assigned' ELSE @from END;
        UPDATE dbo.Complaints
        SET AssignedUserId = @AssignedUserId, Status = @to, AssignedTeamId = COALESCE(AssignedTeamId, @userTeam), UpdatedAt = SYSUTCDATETIME()
        WHERE ComplaintId = @ComplaintId;
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, FromStatus, ToStatus, Detail, ActorUserId)
        VALUES (@ComplaintId, 'Assigned', @from, @to, CONCAT('assignee=', @AssignedUserId), @ActorUserId);
    COMMIT;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Complaint_Escalate @ComplaintId int, @Reason nvarchar(1000), @ActorUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @from varchar(20), @level tinyint, @escTeam int, @msg nvarchar(200);
    IF @Reason IS NULL OR LTRIM(RTRIM(@Reason)) = '' THROW 50002, 'A reason is required to escalate.', 1;
    SELECT TOP (1) @escTeam = TeamId FROM dbo.Teams WHERE IsEscalationTeam = 1 ORDER BY TeamId;
    BEGIN TRAN;
        SELECT @from = Status, @level = EscalationLevel FROM dbo.Complaints WITH (UPDLOCK, ROWLOCK) WHERE ComplaintId = @ComplaintId AND IsDeleted = 0;
        IF @from IS NULL THROW 50003, 'Complaint not found.', 1;
        IF NOT EXISTS (SELECT 1 FROM dbo.WorkflowTransitions WHERE FromStatus = @from AND ToStatus = 'Escalated')
        BEGIN
            SET @msg = CONCAT('Cannot escalate from status ', @from, '.');
            THROW 50001, @msg, 1;
        END
        IF @level >= 3 THROW 50004, 'Maximum escalation level reached.', 1;
        UPDATE dbo.Complaints
        SET Status = 'Escalated', EscalationLevel = @level + 1, AssignedTeamId = COALESCE(@escTeam, AssignedTeamId), AssignedUserId = NULL,
            SlaDueAt = DATEADD(HOUR, 24, SYSUTCDATETIME()), UpdatedAt = SYSUTCDATETIME()
        WHERE ComplaintId = @ComplaintId;
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, FromStatus, ToStatus, Detail, ActorUserId)
        VALUES (@ComplaintId, 'Escalated', @from, 'Escalated', CONCAT('Level ', @level + 1, ': ', @Reason), @ActorUserId);
    COMMIT;
END
GO

/* SLA sweep: escalates open, overdue complaints (PendingCustomer is excluded - the clock is with the customer). */
CREATE OR ALTER PROCEDURE dbo.usp_Complaint_AutoEscalateOverdue @ActorUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @escTeam int, @now datetime2(0) = SYSUTCDATETIME();
    DECLARE @changed TABLE (ComplaintId int PRIMARY KEY, FromStatus varchar(20), NewLevel tinyint);
    SELECT TOP (1) @escTeam = TeamId FROM dbo.Teams WHERE IsEscalationTeam = 1 ORDER BY TeamId;
    BEGIN TRAN;
        UPDATE c
        SET Status = 'Escalated', EscalationLevel = c.EscalationLevel + 1, AssignedTeamId = COALESCE(@escTeam, c.AssignedTeamId),
            AssignedUserId = NULL, SlaDueAt = DATEADD(HOUR, 24, @now), UpdatedAt = @now
        OUTPUT inserted.ComplaintId, deleted.Status, inserted.EscalationLevel INTO @changed
        FROM dbo.Complaints c
        JOIN dbo.WorkflowTransitions w ON w.FromStatus = c.Status AND w.ToStatus = 'Escalated'
        WHERE c.IsDeleted = 0 AND c.SlaDueAt < @now AND c.EscalationLevel < 3 AND c.Status NOT IN ('PendingCustomer','Resolved','Closed');
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, FromStatus, ToStatus, Detail, ActorUserId)
        SELECT ComplaintId, 'Escalated', FromStatus, 'Escalated', CONCAT('SLA breached - auto-escalated to level ', NewLevel), @ActorUserId FROM @changed;
        DECLARE @count nvarchar(50) = CONCAT((SELECT COUNT(*) FROM @changed), ' escalated');
        EXEC dbo.usp_Audit_Log @ActorUserId, 'SlaSweep', 'Complaint', NULL, @count;
    COMMIT;
    SELECT ComplaintId FROM @changed;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Complaint_Resolve
    @ComplaintId int, @ResolutionSummary nvarchar(2000), @ResolutionOutcome varchar(20), @ActorUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @from varchar(20), @msg nvarchar(200);
    IF @ResolutionSummary IS NULL OR LTRIM(RTRIM(@ResolutionSummary)) = '' THROW 50002, 'A resolution summary is required.', 1;
    BEGIN TRAN;
        SELECT @from = Status FROM dbo.Complaints WITH (UPDLOCK, ROWLOCK) WHERE ComplaintId = @ComplaintId AND IsDeleted = 0;
        IF @from IS NULL THROW 50003, 'Complaint not found.', 1;
        IF NOT EXISTS (SELECT 1 FROM dbo.WorkflowTransitions WHERE FromStatus = @from AND ToStatus = 'Resolved')
        BEGIN
            SET @msg = CONCAT('Cannot resolve from status ', @from, '.');
            THROW 50001, @msg, 1;
        END
        UPDATE dbo.Complaints
        SET Status = 'Resolved', ResolutionSummary = @ResolutionSummary, ResolutionOutcome = @ResolutionOutcome,
            ResolvedAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME()
        WHERE ComplaintId = @ComplaintId;
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, FromStatus, ToStatus, Detail, ActorUserId)
        VALUES (@ComplaintId, 'Resolved', @from, 'Resolved', CONCAT(@ResolutionOutcome, ': ', LEFT(@ResolutionSummary, 900)), @ActorUserId);

        -- FEEDBACK LOOP: capture what happened to every reviewed AI suggestion now that the outcome is known.
        INSERT dbo.AiFeedback (SuggestionId, ComplaintId, CategoryId, SuggestionType, Decision, ResolutionOutcome)
        SELECT s.SuggestionId, s.ComplaintId, c.CategoryId, s.Type,
               CASE WHEN s.Status = 'Rejected' THEN 'Rejected' WHEN s.EditedContent IS NOT NULL THEN 'Edited' ELSE 'Approved' END,
               @ResolutionOutcome
        FROM dbo.AiSuggestions s JOIN dbo.Complaints c ON c.ComplaintId = s.ComplaintId
        WHERE s.ComplaintId = @ComplaintId AND s.Status IN ('Approved','Rejected')
          AND NOT EXISTS (SELECT 1 FROM dbo.AiFeedback f WHERE f.SuggestionId = s.SuggestionId);
    COMMIT;
END
GO

/* Customer (or agent on their behalf) rates the outcome; the rating is copied onto the AI feedback rows. */
CREATE OR ALTER PROCEDURE dbo.usp_Complaint_RecordSatisfaction @ComplaintId int, @Rating tinyint, @Comment nvarchar(500) = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    IF @Rating NOT BETWEEN 1 AND 5 THROW 50004, 'Rating must be between 1 and 5.', 1;
    BEGIN TRAN;
        UPDATE dbo.Complaints SET SatisfactionRating = @Rating, SatisfactionComment = @Comment, UpdatedAt = SYSUTCDATETIME()
        WHERE ComplaintId = @ComplaintId AND IsDeleted = 0 AND Status IN ('Resolved','Closed');
        IF @@ROWCOUNT = 0 THROW 50004, 'Only resolved or closed complaints can be rated.', 1;
        UPDATE dbo.AiFeedback SET Satisfaction = @Rating WHERE ComplaintId = @ComplaintId;
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, Detail) VALUES (@ComplaintId, 'Rated', CONCAT('rating=', @Rating));
    COMMIT;
END
GO

/* ---------- Bulk operations (set-based, table-valued parameter) ---------- */
CREATE OR ALTER PROCEDURE dbo.usp_Complaint_BulkAssign @Ids dbo.IdList READONLY, @AssignedUserId int, @ActorUserId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.Users WHERE UserId = @AssignedUserId AND IsActive = 1) THROW 50004, 'Assignee does not exist or is inactive.', 1;
    DECLARE @changed TABLE (ComplaintId int PRIMARY KEY, FromStatus varchar(20), ToStatus varchar(20));
    DECLARE @userTeam int = (SELECT TeamId FROM dbo.Users WHERE UserId = @AssignedUserId);
    BEGIN TRAN;
        UPDATE c
        SET AssignedUserId = @AssignedUserId, AssignedTeamId = COALESCE(c.AssignedTeamId, @userTeam), UpdatedAt = SYSUTCDATETIME(),
            Status = CASE WHEN c.Status IN ('New','Triaged','Escalated') THEN 'Assigned' ELSE c.Status END
        OUTPUT inserted.ComplaintId, deleted.Status, inserted.Status INTO @changed
        FROM dbo.Complaints c JOIN @Ids i ON i.Id = c.ComplaintId
        WHERE c.IsDeleted = 0 AND c.Status IN ('New','Triaged','Escalated','Assigned','InProgress','PendingCustomer');
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, FromStatus, ToStatus, Detail, ActorUserId)
        SELECT ComplaintId, 'Assigned', FromStatus, ToStatus, CONCAT('bulk assignee=', @AssignedUserId), @ActorUserId FROM @changed;
        DECLARE @detail nvarchar(200) = CONCAT((SELECT COUNT(*) FROM @changed), ' complaints -> user ', @AssignedUserId);
        EXEC dbo.usp_Audit_Log @ActorUserId, 'BulkAssign', 'Complaint', NULL, @detail;
    COMMIT;
    SELECT Updated = (SELECT COUNT(*) FROM @changed), Skipped = (SELECT COUNT(*) FROM @Ids) - (SELECT COUNT(*) FROM @changed);
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Complaint_BulkTransition @Ids dbo.IdList READONLY, @ToStatus varchar(20), @ActorUserId int = NULL, @Note nvarchar(1000) = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    IF @ToStatus IN ('Assigned','Resolved','Escalated') THROW 50004, 'This status cannot be set in bulk.', 1;
    DECLARE @changed TABLE (ComplaintId int PRIMARY KEY, FromStatus varchar(20));
    BEGIN TRAN;
        -- Only rows whose current status has a legal edge to @ToStatus are updated; the rest are reported as skipped.
        UPDATE c
        SET Status = @ToStatus, UpdatedAt = SYSUTCDATETIME(),
            ClosedAt = CASE WHEN @ToStatus = 'Closed' THEN SYSUTCDATETIME() ELSE c.ClosedAt END,
            ResolvedAt = CASE WHEN c.Status = 'Resolved' AND @ToStatus <> 'Closed' THEN NULL ELSE c.ResolvedAt END
        OUTPUT inserted.ComplaintId, deleted.Status INTO @changed
        FROM dbo.Complaints c
        JOIN @Ids i ON i.Id = c.ComplaintId
        JOIN dbo.WorkflowTransitions w ON w.FromStatus = c.Status AND w.ToStatus = @ToStatus
        WHERE c.IsDeleted = 0 AND (w.RequiresNote = 0 OR (@Note IS NOT NULL AND LTRIM(RTRIM(@Note)) <> ''));
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, FromStatus, ToStatus, Detail, ActorUserId)
        SELECT ComplaintId, 'StatusChanged', FromStatus, @ToStatus, CONCAT('bulk: ', @Note), @ActorUserId FROM @changed;
        DECLARE @detail nvarchar(200) = CONCAT((SELECT COUNT(*) FROM @changed), ' complaints -> ', @ToStatus);
        EXEC dbo.usp_Audit_Log @ActorUserId, 'BulkTransition', 'Complaint', NULL, @detail;
    COMMIT;
    SELECT Updated = (SELECT COUNT(*) FROM @changed), Skipped = (SELECT COUNT(*) FROM @Ids) - (SELECT COUNT(*) FROM @changed);
END
GO

/* ============================ COMMUNICATIONS ============================ */
CREATE OR ALTER PROCEDURE dbo.usp_Communication_Add
    @ComplaintId int, @Direction varchar(10), @Channel varchar(20) = 'Web', @Body nvarchar(4000),
    @AuthorUserId int = NULL, @AiSuggestionId int = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @status varchar(20);
    BEGIN TRAN;
        SELECT @status = Status FROM dbo.Complaints WITH (UPDLOCK, ROWLOCK) WHERE ComplaintId = @ComplaintId AND IsDeleted = 0;
        IF @status IS NULL THROW 50003, 'Complaint not found.', 1;
        IF @status = 'Closed' AND @Direction = 'Inbound' THROW 50004, 'This complaint is closed and cannot receive new messages.', 1;
        INSERT dbo.Communications (ComplaintId, Direction, Channel, Body, AuthorUserId, AiSuggestionId)
        VALUES (@ComplaintId, @Direction, @Channel, @Body, @AuthorUserId, @AiSuggestionId);
        -- A customer reply while we were waiting for them puts the case back in progress.
        IF @Direction = 'Inbound' AND @status = 'PendingCustomer'
        BEGIN
            UPDATE dbo.Complaints SET Status = 'InProgress', UpdatedAt = SYSUTCDATETIME() WHERE ComplaintId = @ComplaintId;
            INSERT dbo.ComplaintEvents (ComplaintId, EventType, FromStatus, ToStatus, Detail) VALUES (@ComplaintId, 'StatusChanged', 'PendingCustomer', 'InProgress', 'Customer replied');
        END
        -- Record that an approved AI draft was actually sent (used by the feedback loop).
        IF @AiSuggestionId IS NOT NULL
            UPDATE dbo.AiSuggestions SET UsedAt = SYSUTCDATETIME() WHERE SuggestionId = @AiSuggestionId AND Status = 'Approved';
    COMMIT;
END
GO

/* Staff view (@IncludeInternal = 1): events + messages + internal notes. Customer view: Inbound/Outbound messages only. */
CREATE OR ALTER PROCEDURE dbo.usp_Timeline_Get @ComplaintId int, @IncludeInternal bit = 0
AS
BEGIN
    SET NOCOUNT ON;
    SELECT * FROM (
        SELECT ItemType = 'Message', CreatedAt = c.CreatedAt, Title = c.Direction, Body = c.Body, Direction = c.Direction, Channel = c.Channel,
               Actor = u.DisplayName, FromStatus = CAST(NULL AS varchar(20)), ToStatus = CAST(NULL AS varchar(20)), AiSuggestionId = c.AiSuggestionId
        FROM dbo.Communications c LEFT JOIN dbo.Users u ON u.UserId = c.AuthorUserId
        WHERE c.ComplaintId = @ComplaintId AND (@IncludeInternal = 1 OR c.Direction <> 'Internal')
        UNION ALL
        SELECT 'Event', e.CreatedAt, e.EventType, e.Detail, NULL, NULL, u.DisplayName, e.FromStatus, e.ToStatus, NULL
        FROM dbo.ComplaintEvents e LEFT JOIN dbo.Users u ON u.UserId = e.ActorUserId
        WHERE e.ComplaintId = @ComplaintId AND @IncludeInternal = 1
    ) t
    ORDER BY t.CreatedAt, t.ItemType;
END
GO

/* ============================ AI ============================ */
CREATE OR ALTER PROCEDURE dbo.usp_AiLog_Insert
    @ComplaintId int = NULL, @UserId int = NULL, @Operation varchar(30), @Model nvarchar(100), @PromptVersion varchar(30),
    @RequestPayload nvarchar(max) = NULL, @ResponsePayload nvarchar(max) = NULL, @Outcome varchar(20),
    @ErrorMessage nvarchar(1000) = NULL, @DurationMs int = NULL, @PromptTokens int = NULL, @CompletionTokens int = NULL
AS
BEGIN
    SET NOCOUNT ON;
    INSERT dbo.AiRequestLog (ComplaintId, UserId, Operation, Model, PromptVersion, RequestPayload, ResponsePayload, Outcome, ErrorMessage, DurationMs, PromptTokens, CompletionTokens)
    VALUES (@ComplaintId, @UserId, @Operation, @Model, @PromptVersion, @RequestPayload, @ResponsePayload, @Outcome, @ErrorMessage, @DurationMs, @PromptTokens, @CompletionTokens);
    SELECT CAST(SCOPE_IDENTITY() AS bigint) AS LogId;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_AiLog_Search
    @Operation varchar(30) = NULL, @Outcome varchar(20) = NULL, @ComplaintId int = NULL,
    @FromDate datetime2(0) = NULL, @ToDate datetime2(0) = NULL, @Page int = 1, @PageSize int = 25
AS
BEGIN
    SET NOCOUNT ON;
    SELECT l.LogId, l.ComplaintId, l.UserId, UserName = ISNULL(u.DisplayName, 'system'), l.Operation, l.Model, l.PromptVersion,
           l.RequestPayload, l.ResponsePayload, l.Outcome, l.ErrorMessage, l.DurationMs, l.PromptTokens, l.CompletionTokens, l.CreatedAt,
           TotalCount = COUNT(*) OVER ()
    FROM dbo.AiRequestLog l LEFT JOIN dbo.Users u ON u.UserId = l.UserId
    WHERE (@Operation IS NULL OR l.Operation = @Operation) AND (@Outcome IS NULL OR l.Outcome = @Outcome)
      AND (@ComplaintId IS NULL OR l.ComplaintId = @ComplaintId)
      AND (@FromDate IS NULL OR l.CreatedAt >= @FromDate) AND (@ToDate IS NULL OR l.CreatedAt < @ToDate)
    ORDER BY l.LogId DESC
    OFFSET (@Page - 1) * @PageSize ROWS FETCH NEXT @PageSize ROWS ONLY
    OPTION (RECOMPILE);
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_AiSuggestion_Create
    @ComplaintId int, @Type varchar(20), @Content nvarchar(max), @Confidence decimal(4,3) = NULL,
    @PromptVersion varchar(30), @AiLogId bigint = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    BEGIN TRAN;
        -- A newer draft replaces any still-pending older one of the same type so the review queue never fills with stale items.
        UPDATE dbo.AiSuggestions SET Status = 'Superseded' WHERE ComplaintId = @ComplaintId AND Type = @Type AND Status = 'Pending';
        INSERT dbo.AiSuggestions (ComplaintId, Type, Content, Confidence, PromptVersion, AiLogId)
        VALUES (@ComplaintId, @Type, @Content, @Confidence, @PromptVersion, @AiLogId);
        DECLARE @id int = SCOPE_IDENTITY();
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, Detail) VALUES (@ComplaintId, 'AiSuggestionCreated', CONCAT(@Type, ' #', @id, ' (', @PromptVersion, ')'));
    COMMIT;
    SELECT @id AS SuggestionId;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_AiSuggestion_GetById @SuggestionId int
AS
BEGIN
    SET NOCOUNT ON;
    SELECT s.SuggestionId, s.ComplaintId, c.TrackingNumber, ComplaintSubject = c.Subject, s.Type, s.Status, s.Content, s.EditedContent,
           s.Confidence, s.PromptVersion, s.AiLogId, s.ReviewedBy, ReviewerName = r.DisplayName, s.ReviewedAt, s.ReviewNote, s.UsedAt, s.CreatedAt
    FROM dbo.AiSuggestions s JOIN dbo.Complaints c ON c.ComplaintId = s.ComplaintId LEFT JOIN dbo.Users r ON r.UserId = s.ReviewedBy
    WHERE s.SuggestionId = @SuggestionId;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_AiSuggestion_Search
    @Status varchar(15) = NULL, @Type varchar(20) = NULL, @ComplaintId int = NULL, @Page int = 1, @PageSize int = 20
AS
BEGIN
    SET NOCOUNT ON;
    SELECT s.SuggestionId, s.ComplaintId, c.TrackingNumber, ComplaintSubject = c.Subject, s.Type, s.Status, s.Content, s.EditedContent,
           s.Confidence, s.PromptVersion, s.AiLogId, s.ReviewedBy, ReviewerName = r.DisplayName, s.ReviewedAt, s.ReviewNote, s.UsedAt, s.CreatedAt,
           TotalCount = COUNT(*) OVER ()
    FROM dbo.AiSuggestions s JOIN dbo.Complaints c ON c.ComplaintId = s.ComplaintId LEFT JOIN dbo.Users r ON r.UserId = s.ReviewedBy
    WHERE c.IsDeleted = 0 AND (@Status IS NULL OR s.Status = @Status) AND (@Type IS NULL OR s.Type = @Type)
      AND (@ComplaintId IS NULL OR s.ComplaintId = @ComplaintId)
    ORDER BY s.CreatedAt DESC, s.SuggestionId DESC
    OFFSET (@Page - 1) * @PageSize ROWS FETCH NEXT @PageSize ROWS ONLY
    OPTION (RECOMPILE);
END
GO

/* Approve (optionally with edits) or reject. Only Pending suggestions can be reviewed. */
CREATE OR ALTER PROCEDURE dbo.usp_AiSuggestion_Review
    @SuggestionId int, @Decision varchar(10), @EditedContent nvarchar(max) = NULL, @ReviewerUserId int, @ReviewNote nvarchar(500) = NULL
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    IF @Decision NOT IN ('Approved','Rejected') THROW 50004, 'Decision must be Approved or Rejected.', 1;
    DECLARE @complaintId int, @type varchar(20);
    BEGIN TRAN;
        UPDATE dbo.AiSuggestions
        SET Status = @Decision,
            EditedContent = CASE WHEN @Decision = 'Approved' AND @EditedContent IS NOT NULL AND @EditedContent <> Content THEN @EditedContent END,
            ReviewedBy = @ReviewerUserId, ReviewedAt = SYSUTCDATETIME(), ReviewNote = @ReviewNote
        WHERE SuggestionId = @SuggestionId AND Status = 'Pending';
        IF @@ROWCOUNT = 0 THROW 50005, 'Suggestion does not exist or has already been reviewed.', 1;
        SELECT @complaintId = ComplaintId, @type = Type FROM dbo.AiSuggestions WHERE SuggestionId = @SuggestionId;
        INSERT dbo.ComplaintEvents (ComplaintId, EventType, Detail, ActorUserId)
        VALUES (@complaintId, 'AiSuggestionReviewed', CONCAT(@type, ' #', @SuggestionId, ' ', @Decision), @ReviewerUserId);
        DECLARE @idText varchar(50) = CAST(@SuggestionId AS varchar(50)), @detail nvarchar(200) = CONCAT(@type, ' ', @Decision);
        EXEC dbo.usp_Audit_Log @ReviewerUserId, 'AiSuggestionReviewed', 'AiSuggestion', @idText, @detail;
    COMMIT;
END
GO

/* Feedback loop read side: past approved/edited drafts from complaints in the same category that satisfied the customer.
   Edited drafts sort first - a human-corrected answer is the strongest learning signal. */
CREATE OR ALTER PROCEDURE dbo.usp_Ai_GetFeedbackExamples @CategoryId int, @Type varchar(20), @Top int = 3
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP (@Top)
           f.SuggestionType, ComplaintSubject = LEFT(c.Subject, 200), ComplaintExcerpt = LEFT(c.Description, 400),
           f.ResolutionOutcome, Content = LEFT(COALESCE(s.EditedContent, s.Content), 1200), f.Satisfaction,
           WasEdited = CAST(CASE WHEN f.Decision = 'Edited' THEN 1 ELSE 0 END AS bit)
    FROM dbo.AiFeedback f
    JOIN dbo.AiSuggestions s ON s.SuggestionId = f.SuggestionId
    JOIN dbo.Complaints c ON c.ComplaintId = f.ComplaintId
    WHERE f.CategoryId = @CategoryId AND f.SuggestionType = @Type AND f.Decision IN ('Approved','Edited')
      AND f.Satisfaction >= 4 AND (s.Type <> 'Response' OR s.UsedAt IS NOT NULL)   -- a response only counts if it was really sent
    ORDER BY CASE WHEN f.Decision = 'Edited' THEN 1 ELSE 0 END DESC, f.Satisfaction DESC, f.CreatedAt DESC;
END
GO

/* ============================ REPORTING ============================ */
CREATE OR ALTER PROCEDURE dbo.usp_Report_DashboardSummary @TeamId int = NULL
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @now datetime2(0) = SYSUTCDATETIME(), @today datetime2(0) = CAST(CAST(SYSUTCDATETIME() AS date) AS datetime2(0)),
            @d30 datetime2(0) = DATEADD(DAY, -30, SYSUTCDATETIME());

    -- Result set 1: KPIs
    SELECT OpenCount        = ISNULL(SUM(CASE WHEN c.Status NOT IN ('Resolved','Closed') THEN 1 ELSE 0 END), 0),
           NewToday         = ISNULL(SUM(CASE WHEN c.CreatedAt >= @today THEN 1 ELSE 0 END), 0),
           OverdueCount     = ISNULL(SUM(CASE WHEN c.SlaDueAt < @now AND c.Status NOT IN ('Resolved','Closed') THEN 1 ELSE 0 END), 0),
           EscalatedCount   = ISNULL(SUM(CASE WHEN c.Status = 'Escalated' THEN 1 ELSE 0 END), 0),
           UnassignedCount  = ISNULL(SUM(CASE WHEN c.AssignedUserId IS NULL AND c.Status NOT IN ('Resolved','Closed') THEN 1 ELSE 0 END), 0),
           ResolvedLast30   = ISNULL(SUM(CASE WHEN c.ResolvedAt >= @d30 THEN 1 ELSE 0 END), 0),
           AvgResolutionHours = ISNULL(AVG(CASE WHEN c.ResolvedAt >= @d30 THEN CAST(DATEDIFF(MINUTE, c.CreatedAt, c.ResolvedAt) AS decimal(18,2)) / 60.0 END), 0),
           AvgSatisfaction  = ISNULL(AVG(CAST(c.SatisfactionRating AS decimal(4,2))), 0),
           PendingAiReview  = (SELECT COUNT(*) FROM dbo.AiSuggestions WHERE Status = 'Pending')
    FROM dbo.Complaints c WHERE c.IsDeleted = 0 AND (@TeamId IS NULL OR c.AssignedTeamId = @TeamId);

    -- Result set 2: by status (all statuses, zero-filled, in workflow order)
    SELECT Name = s.Status, Total = COUNT(c.ComplaintId)
    FROM (VALUES (1,'New'),(2,'Triaged'),(3,'Assigned'),(4,'InProgress'),(5,'PendingCustomer'),(6,'Escalated'),(7,'Resolved'),(8,'Closed')) s(Ord, Status)
    LEFT JOIN dbo.Complaints c ON c.Status = s.Status AND c.IsDeleted = 0 AND (@TeamId IS NULL OR c.AssignedTeamId = @TeamId)
    GROUP BY s.Ord, s.Status ORDER BY s.Ord;

    -- Result set 3: open complaints by priority
    SELECT Name = p.Label, Total = COUNT(c.ComplaintId)
    FROM (VALUES (4,'Critical'),(3,'High'),(2,'Medium'),(1,'Low')) p(Ord, Label)
    LEFT JOIN dbo.Complaints c ON c.Priority = p.Ord AND c.IsDeleted = 0 AND c.Status NOT IN ('Resolved','Closed') AND (@TeamId IS NULL OR c.AssignedTeamId = @TeamId)
    GROUP BY p.Ord, p.Label ORDER BY p.Ord DESC;

    -- Result set 4: open complaints by sentiment
    SELECT Name = ISNULL(c.Sentiment, 'Unknown'), Total = COUNT(*)
    FROM dbo.Complaints c WHERE c.IsDeleted = 0 AND c.Status NOT IN ('Resolved','Closed') AND (@TeamId IS NULL OR c.AssignedTeamId = @TeamId)
    GROUP BY ISNULL(c.Sentiment, 'Unknown');
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Report_Trend @Days int = 14, @TeamId int = NULL
AS
BEGIN
    SET NOCOUNT ON;
    IF @Days < 1 SET @Days = 1;
    IF @Days > 365 SET @Days = 365;
    DECLARE @today date = CAST(SYSUTCDATETIME() AS date);
    ;WITH d AS (
        SELECT CAST(DATEADD(DAY, -(@Days - 1), @today) AS date) AS Day
        UNION ALL SELECT DATEADD(DAY, 1, Day) FROM d WHERE Day < @today
    )
    SELECT d.Day,
           Created  = (SELECT COUNT(*) FROM dbo.Complaints c WHERE c.IsDeleted = 0 AND c.CreatedAt >= d.Day AND c.CreatedAt < DATEADD(DAY, 1, d.Day) AND (@TeamId IS NULL OR c.AssignedTeamId = @TeamId)),
           Resolved = (SELECT COUNT(*) FROM dbo.Complaints c WHERE c.IsDeleted = 0 AND c.ResolvedAt >= d.Day AND c.ResolvedAt < DATEADD(DAY, 1, d.Day) AND (@TeamId IS NULL OR c.AssignedTeamId = @TeamId))
    FROM d ORDER BY d.Day OPTION (MAXRECURSION 400);
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Report_ByCategory @FromDate datetime2(0), @ToDate datetime2(0)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT Category = ISNULL(cat.Name, 'Uncategorized'), Total = COUNT(*),
           Resolved = SUM(CASE WHEN c.ResolvedAt IS NOT NULL THEN 1 ELSE 0 END),
           AvgResolutionHours = ISNULL(AVG(CASE WHEN c.ResolvedAt IS NOT NULL THEN CAST(DATEDIFF(MINUTE, c.CreatedAt, c.ResolvedAt) AS decimal(18,2)) / 60.0 END), 0),
           AvgSatisfaction = ISNULL(AVG(CAST(c.SatisfactionRating AS decimal(4,2))), 0),
           NegativeCount = SUM(CASE WHEN c.Sentiment = 'Negative' THEN 1 ELSE 0 END)
    FROM dbo.Complaints c LEFT JOIN dbo.Categories cat ON cat.CategoryId = c.CategoryId
    WHERE c.IsDeleted = 0 AND c.CreatedAt >= @FromDate AND c.CreatedAt < @ToDate
    GROUP BY ISNULL(cat.Name, 'Uncategorized') ORDER BY COUNT(*) DESC;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Report_AgentPerformance @FromDate datetime2(0), @ToDate datetime2(0)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT Agent = u.DisplayName, Team = t.Name,
           OpenAssigned = SUM(CASE WHEN c.Status NOT IN ('Resolved','Closed') THEN 1 ELSE 0 END),
           ResolvedInPeriod = SUM(CASE WHEN c.ResolvedAt >= @FromDate AND c.ResolvedAt < @ToDate THEN 1 ELSE 0 END),
           AvgResolutionHours = ISNULL(AVG(CASE WHEN c.ResolvedAt >= @FromDate AND c.ResolvedAt < @ToDate THEN CAST(DATEDIFF(MINUTE, c.CreatedAt, c.ResolvedAt) AS decimal(18,2)) / 60.0 END), 0),
           OverdueOpen = SUM(CASE WHEN c.SlaDueAt < SYSUTCDATETIME() AND c.Status NOT IN ('Resolved','Closed') THEN 1 ELSE 0 END),
           AvgSatisfaction = ISNULL(AVG(CAST(c.SatisfactionRating AS decimal(4,2))), 0)
    FROM dbo.Users u LEFT JOIN dbo.Teams t ON t.TeamId = u.TeamId
    JOIN dbo.Complaints c ON c.AssignedUserId = u.UserId AND c.IsDeleted = 0
    GROUP BY u.DisplayName, t.Name ORDER BY ResolvedInPeriod DESC;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Report_AiEffectiveness @FromDate datetime2(0), @ToDate datetime2(0)
AS
BEGIN
    SET NOCOUNT ON;
    -- Result set 1: what reviewers did with each suggestion type
    SELECT Type = s.Type, Generated = COUNT(*),
           Approved = SUM(CASE WHEN s.Status = 'Approved' AND s.EditedContent IS NULL THEN 1 ELSE 0 END),
           Edited   = SUM(CASE WHEN s.Status = 'Approved' AND s.EditedContent IS NOT NULL THEN 1 ELSE 0 END),
           Rejected = SUM(CASE WHEN s.Status = 'Rejected' THEN 1 ELSE 0 END),
           Pending  = SUM(CASE WHEN s.Status = 'Pending' THEN 1 ELSE 0 END),
           AvgSatisfaction = ISNULL((SELECT AVG(CAST(f.Satisfaction AS decimal(4,2))) FROM dbo.AiFeedback f WHERE f.SuggestionType = s.Type AND f.Decision <> 'Rejected' AND f.Satisfaction IS NOT NULL), 0)
    FROM dbo.AiSuggestions s WHERE s.CreatedAt >= @FromDate AND s.CreatedAt < @ToDate AND s.Status <> 'Superseded'
    GROUP BY s.Type;
    -- Result set 2: Qwen call health
    SELECT Operation, Calls = COUNT(*),
           Success = SUM(CASE WHEN Outcome = 'Success' THEN 1 ELSE 0 END),
           InvalidResponse = SUM(CASE WHEN Outcome = 'InvalidResponse' THEN 1 ELSE 0 END),
           Failed = SUM(CASE WHEN Outcome = 'Failed' THEN 1 ELSE 0 END),
           AvgDurationMs = ISNULL(AVG(DurationMs), 0), PromptTokens = ISNULL(SUM(PromptTokens), 0), CompletionTokens = ISNULL(SUM(CompletionTokens), 0)
    FROM dbo.AiRequestLog WHERE CreatedAt >= @FromDate AND CreatedAt < @ToDate GROUP BY Operation;
END
GO
