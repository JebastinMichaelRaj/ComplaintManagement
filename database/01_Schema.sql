/* =====================================================================
   01_Schema.sql  -  Complaint Management System
   Creates the database, tables, constraints, table type and indexes.
   Run ONCE against a new/empty database (tables are guarded, indexes are not).
   Target: SQL Server 2019+ (also works on 2017/Azure SQL).
   All timestamps are stored in UTC (datetime2).
   ===================================================================== */
IF DB_ID(N'ComplaintDb') IS NULL
    CREATE DATABASE ComplaintDb;
GO
USE ComplaintDb;
GO

/* ---------- Reference / security tables ---------- */
IF OBJECT_ID(N'dbo.Roles') IS NULL
CREATE TABLE dbo.Roles (
    RoleId  int IDENTITY(1,1) CONSTRAINT PK_Roles PRIMARY KEY,
    Name    nvarchar(30) NOT NULL CONSTRAINT UQ_Roles_Name UNIQUE
);
GO
IF OBJECT_ID(N'dbo.Teams') IS NULL
CREATE TABLE dbo.Teams (
    TeamId           int IDENTITY(1,1) CONSTRAINT PK_Teams PRIMARY KEY,
    Name             nvarchar(80) NOT NULL CONSTRAINT UQ_Teams_Name UNIQUE,
    IsEscalationTeam bit NOT NULL CONSTRAINT DF_Teams_Esc DEFAULT 0,   -- target of escalations
    IsDefaultTeam    bit NOT NULL CONSTRAINT DF_Teams_Def DEFAULT 0    -- fallback when no routing rule matches
);
GO
IF OBJECT_ID(N'dbo.Users') IS NULL
CREATE TABLE dbo.Users (
    UserId           int IDENTITY(1,1) CONSTRAINT PK_Users PRIMARY KEY,
    Username         nvarchar(60)  NOT NULL CONSTRAINT UQ_Users_Username UNIQUE,
    Email            nvarchar(256) NOT NULL CONSTRAINT UQ_Users_Email UNIQUE,
    DisplayName      nvarchar(120) NOT NULL,
    PasswordHash     nvarchar(300) NOT NULL,         -- "v1.<iterations>.<salt>.<hash>" (PBKDF2-SHA256)
    RoleId           int NOT NULL CONSTRAINT FK_Users_Roles REFERENCES dbo.Roles(RoleId),
    TeamId           int NULL     CONSTRAINT FK_Users_Teams REFERENCES dbo.Teams(TeamId),
    IsActive         bit NOT NULL CONSTRAINT DF_Users_Active DEFAULT 1,
    FailedLoginCount int NOT NULL CONSTRAINT DF_Users_Failed DEFAULT 0,
    LockoutUntil     datetime2(0) NULL,
    LastLoginAt      datetime2(0) NULL,
    CreatedAt        datetime2(0) NOT NULL CONSTRAINT DF_Users_Created DEFAULT SYSUTCDATETIME()
);
GO
IF OBJECT_ID(N'dbo.Categories') IS NULL
CREATE TABLE dbo.Categories (
    CategoryId  int IDENTITY(1,1) CONSTRAINT PK_Categories PRIMARY KEY,
    Name        nvarchar(80)  NOT NULL CONSTRAINT UQ_Categories_Name UNIQUE,
    Description nvarchar(300) NULL,                  -- also shown to Qwen to improve categorisation
    IsActive    bit NOT NULL CONSTRAINT DF_Categories_Active DEFAULT 1
);
GO
/* Routing: first matching rule wins (category-specific beats wildcard, higher MinPriority beats lower).
   The decision itself is made in C# (RoutingService) so it can be unit tested. */
IF OBJECT_ID(N'dbo.RoutingRules') IS NULL
CREATE TABLE dbo.RoutingRules (
    RuleId      int IDENTITY(1,1) CONSTRAINT PK_RoutingRules PRIMARY KEY,
    CategoryId  int NULL CONSTRAINT FK_RoutingRules_Cat REFERENCES dbo.Categories(CategoryId), -- NULL = any category
    MinPriority tinyint NOT NULL CONSTRAINT CK_RoutingRules_Prio CHECK (MinPriority BETWEEN 1 AND 4),
    TeamId      int NOT NULL CONSTRAINT FK_RoutingRules_Team REFERENCES dbo.Teams(TeamId),
    SlaHours    int NOT NULL CONSTRAINT CK_RoutingRules_Sla CHECK (SlaHours BETWEEN 1 AND 2160),
    IsActive    bit NOT NULL CONSTRAINT DF_RoutingRules_Active DEFAULT 1
);
GO
/* Allowed workflow edges. Enforced inside usp_Complaint_* procedures and mirrored read-only by the app. */
IF OBJECT_ID(N'dbo.WorkflowTransitions') IS NULL
CREATE TABLE dbo.WorkflowTransitions (
    FromStatus   varchar(20) NOT NULL,
    ToStatus     varchar(20) NOT NULL,
    RequiresNote bit NOT NULL CONSTRAINT DF_Wf_Note DEFAULT 0,
    CONSTRAINT PK_WorkflowTransitions PRIMARY KEY (FromStatus, ToStatus)
);
GO

/* ---------- Complaints ---------- */
IF NOT EXISTS (SELECT 1 FROM sys.sequences WHERE name = N'TrackingSeq')
    CREATE SEQUENCE dbo.TrackingSeq AS int START WITH 100001 INCREMENT BY 1;
GO
IF OBJECT_ID(N'dbo.Complaints') IS NULL
CREATE TABLE dbo.Complaints (
    ComplaintId       int IDENTITY(1,1) CONSTRAINT PK_Complaints PRIMARY KEY,
    TrackingNumber    varchar(20)   NOT NULL CONSTRAINT UQ_Complaints_Tracking UNIQUE,
    CustomerName      nvarchar(120) NOT NULL,
    CustomerEmail     nvarchar(256) NOT NULL,
    CustomerPhone     nvarchar(40)  NULL,
    Subject           nvarchar(200) NOT NULL,
    Description       nvarchar(4000) NOT NULL,
    Channel           varchar(20)   NOT NULL CONSTRAINT DF_Complaints_Channel DEFAULT 'Web',
    CategoryId        int NULL CONSTRAINT FK_Complaints_Category REFERENCES dbo.Categories(CategoryId),
    CategorySource    varchar(10) NULL CONSTRAINT CK_Complaints_CatSrc CHECK (CategorySource IN ('Manual','AI')),
    Priority          tinyint NOT NULL CONSTRAINT DF_Complaints_Prio DEFAULT 2
                      CONSTRAINT CK_Complaints_Prio CHECK (Priority BETWEEN 1 AND 4),   -- 1 Low .. 4 Critical
    Sentiment         varchar(10) NULL CONSTRAINT CK_Complaints_Sent CHECK (Sentiment IN ('Negative','Neutral','Positive')),
    SentimentScore    decimal(4,3) NULL CONSTRAINT CK_Complaints_SentScore CHECK (SentimentScore BETWEEN -1 AND 1),
    Status            varchar(20) NOT NULL CONSTRAINT DF_Complaints_Status DEFAULT 'New'
                      CONSTRAINT CK_Complaints_Status CHECK (Status IN
                        ('New','Triaged','Assigned','InProgress','PendingCustomer','Escalated','Resolved','Closed')),
    AssignedTeamId    int NULL CONSTRAINT FK_Complaints_Team REFERENCES dbo.Teams(TeamId),
    AssignedUserId    int NULL CONSTRAINT FK_Complaints_User REFERENCES dbo.Users(UserId),
    EscalationLevel   tinyint NOT NULL CONSTRAINT DF_Complaints_Esc DEFAULT 0 CONSTRAINT CK_Complaints_Esc CHECK (EscalationLevel BETWEEN 0 AND 3),
    SlaDueAt          datetime2(0) NULL,
    ResolutionSummary nvarchar(2000) NULL,
    ResolutionOutcome varchar(20) NULL CONSTRAINT CK_Complaints_Outcome CHECK (ResolutionOutcome IN
                        ('Remedied','Explained','Refunded','Replaced','Compensated','Unsubstantiated')),
    SatisfactionRating tinyint NULL CONSTRAINT CK_Complaints_Sat CHECK (SatisfactionRating BETWEEN 1 AND 5),
    SatisfactionComment nvarchar(500) NULL,
    IsDeleted         bit NOT NULL CONSTRAINT DF_Complaints_Del DEFAULT 0,   -- soft delete keeps audit trail intact
    CreatedAt         datetime2(0) NOT NULL CONSTRAINT DF_Complaints_Created DEFAULT SYSUTCDATETIME(),
    UpdatedAt         datetime2(0) NOT NULL CONSTRAINT DF_Complaints_Updated DEFAULT SYSUTCDATETIME(),
    ResolvedAt        datetime2(0) NULL,
    ClosedAt          datetime2(0) NULL
);
GO
/* Timeline of state changes and actions (internal). */
IF OBJECT_ID(N'dbo.ComplaintEvents') IS NULL
CREATE TABLE dbo.ComplaintEvents (
    EventId     bigint IDENTITY(1,1) CONSTRAINT PK_ComplaintEvents PRIMARY KEY,
    ComplaintId int NOT NULL CONSTRAINT FK_Events_Complaint REFERENCES dbo.Complaints(ComplaintId),
    EventType   varchar(30) NOT NULL,
    FromStatus  varchar(20) NULL,
    ToStatus    varchar(20) NULL,
    Detail      nvarchar(1000) NULL,
    ActorUserId int NULL CONSTRAINT FK_Events_User REFERENCES dbo.Users(UserId),
    CreatedAt   datetime2(0) NOT NULL CONSTRAINT DF_Events_Created DEFAULT SYSUTCDATETIME()
);
GO
/* Customer communication history (messages to/from the customer and internal notes). */
IF OBJECT_ID(N'dbo.Communications') IS NULL
CREATE TABLE dbo.Communications (
    CommunicationId bigint IDENTITY(1,1) CONSTRAINT PK_Communications PRIMARY KEY,
    ComplaintId     int NOT NULL CONSTRAINT FK_Comm_Complaint REFERENCES dbo.Complaints(ComplaintId),
    Direction       varchar(10) NOT NULL CONSTRAINT CK_Comm_Dir CHECK (Direction IN ('Inbound','Outbound','Internal')),
    Channel         varchar(20) NOT NULL CONSTRAINT DF_Comm_Channel DEFAULT 'Web',
    Body            nvarchar(4000) NOT NULL,
    AuthorUserId    int NULL CONSTRAINT FK_Comm_User REFERENCES dbo.Users(UserId),
    AiSuggestionId  int NULL,        -- FK added after AiSuggestions exists
    CreatedAt       datetime2(0) NOT NULL CONSTRAINT DF_Comm_Created DEFAULT SYSUTCDATETIME()
);
GO

/* ---------- AI tables ---------- */
/* Every call made to Qwen. Request/response payloads are stored for audit; the API key is never logged. */
IF OBJECT_ID(N'dbo.AiRequestLog') IS NULL
CREATE TABLE dbo.AiRequestLog (
    LogId            bigint IDENTITY(1,1) CONSTRAINT PK_AiRequestLog PRIMARY KEY,
    ComplaintId      int NULL CONSTRAINT FK_AiLog_Complaint REFERENCES dbo.Complaints(ComplaintId),
    UserId           int NULL CONSTRAINT FK_AiLog_User REFERENCES dbo.Users(UserId),   -- NULL = system/background
    Operation        varchar(30) NOT NULL,                  -- Analysis | ResponseDraft
    Model            nvarchar(100) NOT NULL,
    PromptVersion    varchar(30) NOT NULL,
    RequestPayload   nvarchar(max) NULL,
    ResponsePayload  nvarchar(max) NULL,
    Outcome          varchar(20) NOT NULL CONSTRAINT CK_AiLog_Outcome CHECK (Outcome IN ('Success','InvalidResponse','Failed')),
    ErrorMessage     nvarchar(1000) NULL,
    DurationMs       int NULL,
    PromptTokens     int NULL,
    CompletionTokens int NULL,
    CreatedAt        datetime2(0) NOT NULL CONSTRAINT DF_AiLog_Created DEFAULT SYSUTCDATETIME()
);
GO
IF OBJECT_ID(N'dbo.AiSuggestions') IS NULL
CREATE TABLE dbo.AiSuggestions (
    SuggestionId  int IDENTITY(1,1) CONSTRAINT PK_AiSuggestions PRIMARY KEY,
    ComplaintId   int NOT NULL CONSTRAINT FK_AiSug_Complaint REFERENCES dbo.Complaints(ComplaintId),
    Type          varchar(20) NOT NULL CONSTRAINT CK_AiSug_Type CHECK (Type IN ('Analysis','Response','ResolutionPath')),
    Status        varchar(15) NOT NULL CONSTRAINT DF_AiSug_Status DEFAULT 'Pending'
                  CONSTRAINT CK_AiSug_Status CHECK (Status IN ('Pending','Approved','Rejected','Superseded')),
    Content       nvarchar(max) NOT NULL,         -- Analysis = JSON, others = plain text
    EditedContent nvarchar(max) NULL,             -- set when a reviewer approved with edits
    Confidence    decimal(4,3) NULL,
    PromptVersion varchar(30) NOT NULL,
    AiLogId       bigint NULL CONSTRAINT FK_AiSug_Log REFERENCES dbo.AiRequestLog(LogId),
    ReviewedBy    int NULL CONSTRAINT FK_AiSug_Reviewer REFERENCES dbo.Users(UserId),
    ReviewedAt    datetime2(0) NULL,
    ReviewNote    nvarchar(500) NULL,
    UsedAt        datetime2(0) NULL,              -- when an approved response was sent to the customer
    CreatedAt     datetime2(0) NOT NULL CONSTRAINT DF_AiSug_Created DEFAULT SYSUTCDATETIME()
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Comm_Suggestion')
    ALTER TABLE dbo.Communications ADD CONSTRAINT FK_Comm_Suggestion FOREIGN KEY (AiSuggestionId) REFERENCES dbo.AiSuggestions(SuggestionId);
GO
/* Feedback loop: one row per reviewed suggestion, written when the complaint is resolved and
   completed when the customer rates the outcome. Successful rows are fed back into future prompts. */
IF OBJECT_ID(N'dbo.AiFeedback') IS NULL
CREATE TABLE dbo.AiFeedback (
    FeedbackId        int IDENTITY(1,1) CONSTRAINT PK_AiFeedback PRIMARY KEY,
    SuggestionId      int NOT NULL CONSTRAINT UQ_AiFeedback_Sug UNIQUE CONSTRAINT FK_AiFb_Sug REFERENCES dbo.AiSuggestions(SuggestionId),
    ComplaintId       int NOT NULL CONSTRAINT FK_AiFb_Complaint REFERENCES dbo.Complaints(ComplaintId),
    CategoryId        int NULL,
    SuggestionType    varchar(20) NOT NULL,
    Decision          varchar(10) NOT NULL CONSTRAINT CK_AiFb_Decision CHECK (Decision IN ('Approved','Edited','Rejected')),
    ResolutionOutcome varchar(20) NULL,
    Satisfaction      tinyint NULL,
    CreatedAt         datetime2(0) NOT NULL CONSTRAINT DF_AiFb_Created DEFAULT SYSUTCDATETIME()
);
GO

/* ---------- Audit ---------- */
IF OBJECT_ID(N'dbo.AuditLog') IS NULL
CREATE TABLE dbo.AuditLog (
    AuditId    bigint IDENTITY(1,1) CONSTRAINT PK_AuditLog PRIMARY KEY,
    UserId     int NULL,                -- no FK on purpose: audit rows must survive user changes
    Action     varchar(50) NOT NULL,
    EntityType varchar(30) NULL,
    EntityId   varchar(50) NULL,
    Details    nvarchar(1000) NULL,
    IpAddress  varchar(45) NULL,
    CreatedAt  datetime2(0) NOT NULL CONSTRAINT DF_Audit_Created DEFAULT SYSUTCDATETIME()
);
GO

/* ---------- Table type for bulk operations ---------- */
IF TYPE_ID(N'dbo.IdList') IS NULL
    CREATE TYPE dbo.IdList AS TABLE (Id int NOT NULL PRIMARY KEY);
GO

/* ---------- Indexes ---------- */
-- Work queues and filters on the complaint list / dashboard
CREATE NONCLUSTERED INDEX IX_Complaints_Status_Priority_Created ON dbo.Complaints (Status, Priority DESC, CreatedAt DESC) INCLUDE (AssignedTeamId, AssignedUserId, CategoryId) WHERE IsDeleted = 0;
CREATE NONCLUSTERED INDEX IX_Complaints_Team_Status  ON dbo.Complaints (AssignedTeamId, Status) WHERE IsDeleted = 0;
CREATE NONCLUSTERED INDEX IX_Complaints_User_Status  ON dbo.Complaints (AssignedUserId, Status) WHERE IsDeleted = 0;
CREATE NONCLUSTERED INDEX IX_Complaints_Category     ON dbo.Complaints (CategoryId) WHERE IsDeleted = 0;
CREATE NONCLUSTERED INDEX IX_Complaints_CustomerEmail ON dbo.Complaints (CustomerEmail);
CREATE NONCLUSTERED INDEX IX_Complaints_CreatedAt    ON dbo.Complaints (CreatedAt DESC) INCLUDE (ResolvedAt, Status) WHERE IsDeleted = 0;
-- SLA sweep only looks at open complaints that have a due date
CREATE NONCLUSTERED INDEX IX_Complaints_SlaDue_Open  ON dbo.Complaints (SlaDueAt) WHERE IsDeleted = 0 AND Status <> 'Resolved' AND Status <> 'Closed';
CREATE NONCLUSTERED INDEX IX_Events_Complaint        ON dbo.ComplaintEvents (ComplaintId, CreatedAt);
CREATE NONCLUSTERED INDEX IX_Comm_Complaint          ON dbo.Communications (ComplaintId, CreatedAt);
CREATE NONCLUSTERED INDEX IX_AiSug_Status_Created    ON dbo.AiSuggestions (Status, CreatedAt DESC) INCLUDE (ComplaintId, Type);
CREATE NONCLUSTERED INDEX IX_AiSug_Complaint         ON dbo.AiSuggestions (ComplaintId, Type, Status);
CREATE NONCLUSTERED INDEX IX_AiLog_Created           ON dbo.AiRequestLog (CreatedAt DESC) INCLUDE (Operation, Outcome);
CREATE NONCLUSTERED INDEX IX_AiLog_Complaint         ON dbo.AiRequestLog (ComplaintId);
CREATE NONCLUSTERED INDEX IX_AiFb_Category           ON dbo.AiFeedback (CategoryId, SuggestionType, Satisfaction DESC);
CREATE NONCLUSTERED INDEX IX_Audit_Created           ON dbo.AuditLog (CreatedAt DESC) INCLUDE (Action, UserId);
CREATE NONCLUSTERED INDEX IX_Users_Role              ON dbo.Users (RoleId, IsActive);
GO
