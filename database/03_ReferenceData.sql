/* =====================================================================
   03_ReferenceData.sql - REQUIRED for the app to work (roles, workflow
   graph, teams, categories, routing rules). Safe to re-run.
   Edit teams / categories / rules to match your organisation.
   ===================================================================== */
USE ComplaintDb;
GO

-- Roles ---------------------------------------------------------------
INSERT dbo.Roles (Name) SELECT v.Name FROM (VALUES (N'Admin'), (N'Supervisor'), (N'Agent')) v(Name)
WHERE NOT EXISTS (SELECT 1 FROM dbo.Roles r WHERE r.Name = v.Name);

-- Teams ---------------------------------------------------------------
INSERT dbo.Teams (Name, IsEscalationTeam, IsDefaultTeam)
SELECT v.Name, v.Esc, v.Def FROM (VALUES
    (N'Customer Care', 0, 1), (N'Billing Support', 0, 0), (N'Technical Support', 0, 0), (N'Escalations', 1, 0)) v(Name, Esc, Def)
WHERE NOT EXISTS (SELECT 1 FROM dbo.Teams t WHERE t.Name = v.Name);

-- Categories (descriptions are sent to Qwen to help it categorise) ----------
INSERT dbo.Categories (Name, Description)
SELECT v.Name, v.Descr FROM (VALUES
    (N'Billing',          N'Incorrect charges, refunds, invoices, payment failures, subscription fees'),
    (N'Product Quality',  N'Defective, damaged or not-as-described products; safety concerns'),
    (N'Delivery',         N'Late, lost or wrongly delivered orders; shipping problems'),
    (N'Customer Service', N'Rude or unhelpful staff, long waits, unresolved previous contacts'),
    (N'Technical',        N'Website, app, login, outage or functionality problems'),
    (N'Privacy & Data',   N'Personal data misuse, unsolicited marketing, data breach, account access by others'),
    (N'Other',            N'Anything that does not fit the other categories')) v(Name, Descr)
WHERE NOT EXISTS (SELECT 1 FROM dbo.Categories c WHERE c.Name = v.Name);

-- Workflow graph (see README for the diagram) -------------------------------------
-- RequiresNote = 1 means the operator must give a reason.
DELETE dbo.WorkflowTransitions;
INSERT dbo.WorkflowTransitions (FromStatus, ToStatus, RequiresNote) VALUES
    ('New','Triaged',0),            ('New','Assigned',0),           ('New','Escalated',0),          ('New','Closed',1),
    ('Triaged','Assigned',0),       ('Triaged','Escalated',0),      ('Triaged','Closed',1),
    ('Assigned','InProgress',0),    ('Assigned','Escalated',0),
    ('InProgress','PendingCustomer',0), ('InProgress','Escalated',0), ('InProgress','Resolved',0),
    ('PendingCustomer','InProgress',0), ('PendingCustomer','Resolved',0), ('PendingCustomer','Closed',1),
    ('Escalated','Assigned',0),     ('Escalated','InProgress',0),   ('Escalated','Resolved',0),
    ('Resolved','Closed',0),        ('Resolved','InProgress',1);   -- reopening needs a reason

-- Routing rules ---------------------------------------------------------------
-- Selection (done in RoutingService.cs): among active rules whose category matches (or is wildcard) and whose
-- MinPriority <= complaint priority, pick the highest MinPriority; ties go to the category-specific rule.
IF NOT EXISTS (SELECT 1 FROM dbo.RoutingRules)
BEGIN
    DECLARE @care int = (SELECT TeamId FROM dbo.Teams WHERE Name = N'Customer Care'),
            @bill int = (SELECT TeamId FROM dbo.Teams WHERE Name = N'Billing Support'),
            @tech int = (SELECT TeamId FROM dbo.Teams WHERE Name = N'Technical Support'),
            @esc  int = (SELECT TeamId FROM dbo.Teams WHERE Name = N'Escalations');
    INSERT dbo.RoutingRules (CategoryId, MinPriority, TeamId, SlaHours)
    SELECT c.CategoryId, v.MinPrio, v.TeamId, v.Sla
    FROM (VALUES
        (N'Billing', 1, @bill, 48), (N'Billing', 3, @bill, 24),
        (N'Technical', 1, @tech, 48), (N'Technical', 3, @tech, 24),
        (N'Product Quality', 1, @care, 72), (N'Product Quality', 3, @care, 24),
        (N'Delivery', 1, @care, 48), (N'Delivery', 3, @care, 24),
        (N'Customer Service', 1, @care, 72),
        (N'Privacy & Data', 1, @esc, 24)) v(Cat, MinPrio, TeamId, Sla)
    JOIN dbo.Categories c ON c.Name = v.Cat;
    -- Wildcards: anything uncategorised goes to Customer Care; Critical always goes to Escalations with a 4h SLA.
    INSERT dbo.RoutingRules (CategoryId, MinPriority, TeamId, SlaHours) VALUES (NULL, 1, @care, 72), (NULL, 4, @esc, 4);
END
GO
