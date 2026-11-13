/* =====================================================================
   04_SampleData.sql - DEVELOPMENT ONLY. Do not run in production.
   Creates demo users and complaints by calling the real stored procedures,
   then back-dates timestamps so the dashboard and reports have a history.

   Demo logins (password for ALL of them:  Passw0rd!Dev):
       admin / supervisor / agent.billing / agent.tech / agent.care
   Safe to run once on a fresh database.
   ===================================================================== */
USE ComplaintDb;
GO
SET NOCOUNT ON;

IF EXISTS (SELECT 1 FROM dbo.Complaints) OR EXISTS (SELECT 1 FROM dbo.Users)
BEGIN
    PRINT 'Sample data skipped: Users/Complaints already contain rows.';
    RETURN;
END

-- PBKDF2-SHA256 (210k iterations) hash of "Passw0rd!Dev" - format understood by PasswordHasher.cs
DECLARE @pw nvarchar(300) = N'v1.210000.EBESExQVFhcYGRobHB0eHw==.K1j5axTB1IP2kn7s/hlbQ+VmI8X3XRjLfmqullsVoTo=';
DECLARE @rAdmin int = (SELECT RoleId FROM dbo.Roles WHERE Name = 'Admin'), @rSup int = (SELECT RoleId FROM dbo.Roles WHERE Name = 'Supervisor'), @rAgent int = (SELECT RoleId FROM dbo.Roles WHERE Name = 'Agent');
DECLARE @tCare int = (SELECT TeamId FROM dbo.Teams WHERE Name = 'Customer Care'), @tBill int = (SELECT TeamId FROM dbo.Teams WHERE Name = 'Billing Support'),
        @tTech int = (SELECT TeamId FROM dbo.Teams WHERE Name = 'Technical Support'), @tEsc int = (SELECT TeamId FROM dbo.Teams WHERE Name = 'Escalations');

INSERT dbo.Users (Username, Email, DisplayName, PasswordHash, RoleId, TeamId) VALUES
    (N'admin',         N'admin@example.test',         N'Alex Admin',       @pw, @rAdmin, NULL),
    (N'supervisor',    N'supervisor@example.test',    N'Sam Supervisor',   @pw, @rSup,   @tEsc),
    (N'agent.billing', N'agent.billing@example.test', N'Bianca Billing',   @pw, @rAgent, @tBill),
    (N'agent.tech',    N'agent.tech@example.test',    N'Tariq Tech',       @pw, @rAgent, @tTech),
    (N'agent.care',    N'agent.care@example.test',    N'Carla Care',       @pw, @rAgent, @tCare);
DECLARE @uAdmin int = (SELECT UserId FROM dbo.Users WHERE Username = 'admin'), @uSup int = (SELECT UserId FROM dbo.Users WHERE Username = 'supervisor');

-- Seed rows ---------------------------------------------------------------------
DECLARE @s TABLE (n int IDENTITY(1,1), Name nvarchar(120), Email nvarchar(256), Subject nvarchar(200), Descr nvarchar(1500), Channel varchar(20),
                  Cat nvarchar(80), Prio tinyint, Sent varchar(10), Team int, Sla int, Agent nvarchar(60), Target varchar(20),
                  DaysAgo int, ResHours int, Outcome varchar(20), Rating tinyint, AiResponse nvarchar(1500), AiEdited bit);
INSERT @s (Name, Email, Subject, Descr, Channel, Cat, Prio, Sent, Team, Sla, Agent, Target, DaysAgo, ResHours, Outcome, Rating, AiResponse, AiEdited) VALUES
 (N'Maria Lopez', N'maria.lopez@example.test', N'Charged twice for March subscription', N'I was billed 29.99 twice on March 3rd for the same subscription. Please refund the duplicate charge.', 'Web', N'Billing', 2, 'Negative', @tBill, 48, 'agent.billing', 'Resolved', 12, 20, 'Refunded', 5,
  N'Hello Maria, thank you for letting us know and we are sorry for the duplicate charge. We have confirmed the second payment was an error and have refunded it to your original payment method; it should appear within 3-5 business days. Kind regards, Customer Care', 0),
 (N'Daniel Weber', N'daniel.weber@example.test', N'Invoice shows wrong VAT number', N'Our invoice 8841 lists an incorrect VAT number. We need a corrected invoice for our accountants.', 'Email', N'Billing', 1, 'Neutral', @tBill, 48, 'agent.billing', 'Resolved', 9, 6, 'Remedied', 4,
  N'Hi Daniel, thanks for flagging this. We have issued a corrected invoice with the VAT number you provided and sent it to your billing email. Please let us know if anything else needs adjusting. Billing Support', 1),
 (N'Priya Nair', N'priya.nair@example.test', N'App crashes on login since update', N'Since the latest update the mobile app crashes every time I try to sign in. I have reinstalled twice.', 'Web', N'Technical', 3, 'Negative', @tTech, 24, 'agent.tech', 'InProgress', 3, NULL, NULL, NULL, NULL, NULL),
 (N'Tom Becker', N'tom.becker@example.test', N'Cannot reset my password', N'The password reset email never arrives, I checked spam.', 'Chat', N'Technical', 2, 'Neutral', @tTech, 48, 'agent.tech', 'PendingCustomer', 4, NULL, NULL, NULL, NULL, NULL),
 (N'Aisha Khan', N'aisha.khan@example.test', N'Parcel marked delivered but never arrived', N'Tracking says delivered on Monday but nothing arrived and nobody signed. This is the second time this year.', 'Web', N'Delivery', 3, 'Negative', @tCare, 24, 'agent.care', 'Escalated', 5, NULL, NULL, NULL, NULL, NULL),
 (N'Lucas Martin', N'lucas.martin@example.test', N'Blender arrived with cracked jug', N'The jug of the blender I ordered was cracked on arrival. Photos attached to the original order.', 'Email', N'Product Quality', 2, 'Negative', @tCare, 72, 'agent.care', 'Resolved', 8, 30, 'Replaced', 5,
  N'Dear Lucas, we are very sorry your blender arrived damaged. A replacement is being shipped today at no cost and you do not need to return the cracked jug. Carla, Customer Care', 0),
 (N'Emma Johansson', N'emma.j@example.test', N'Rude agent on the phone', N'The agent hung up on me after I asked to speak to a manager about my order.', 'Phone', N'Customer Service', 3, 'Negative', @tCare, 72, 'agent.care', 'Assigned', 2, NULL, NULL, NULL, NULL, NULL),
 (N'Noah Fischer', N'noah.fischer@example.test', N'Marketing emails after unsubscribing', N'I unsubscribed in January and still receive weekly promotions. Please stop and delete my data.', 'Web', N'Privacy & Data', 3, 'Negative', @tEsc, 24, 'supervisor', 'InProgress', 6, NULL, NULL, NULL, NULL, NULL),
 (N'Sofia Rossi', N'sofia.rossi@example.test', N'Wrong item delivered', N'I ordered the blue kettle and received a toaster.', 'Web', N'Delivery', 2, 'Neutral', @tCare, 48, 'agent.care', 'Resolved', 15, 50, 'Replaced', 3, NULL, 0),
 (N'Hiro Tanaka', N'hiro.tanaka@example.test', N'Website down during checkout', N'Checkout page shows error 500 for the third day. I cannot complete my order.', 'Web', N'Technical', 4, 'Negative', @tEsc, 4, NULL, 'Triaged', 1, NULL, NULL, NULL, NULL, NULL),
 (N'Olivia Brown', N'olivia.brown@example.test', N'Refund still not received', N'Refund approved three weeks ago has not reached my account. I am getting frustrated.', 'Email', N'Billing', 3, 'Negative', @tBill, 24, NULL, 'Triaged', 1, NULL, NULL, NULL, NULL, NULL),
 (N'James Wilson', N'james.wilson@example.test', N'Great service, small suggestion', N'Support was helpful. It would be nice to see order status in the app.', 'Web', NULL, 1, NULL, NULL, NULL, NULL, 'New', 0, NULL, NULL, NULL, NULL, NULL),
 (N'Chloe Dubois', N'chloe.dubois@example.test', N'Someone else accessed my account', N'I got a notification that my account was opened from another country. I did not do this.', 'Web', NULL, 2, NULL, NULL, NULL, NULL, 'New', 0, NULL, NULL, NULL, NULL, NULL),
 (N'Ravi Patel', N'ravi.patel@example.test', N'Late delivery of birthday gift', N'Ordered with express shipping, arrived 5 days late and missed the birthday.', 'Chat', N'Delivery', 2, 'Negative', @tCare, 48, 'agent.care', 'Closed', 20, 24, 'Compensated', 4, NULL, 0);

DECLARE @i int = 1, @max int = (SELECT COUNT(*) FROM @s), @id int, @tracking varchar(20), @catId int, @agentId int, @sugId int;
DECLARE @name nvarchar(120), @email nvarchar(256), @subject nvarchar(200), @descr nvarchar(1500), @channel varchar(20), @cat nvarchar(80), @prio tinyint,
        @sent varchar(10), @team int, @sla int, @agent nvarchar(60), @target varchar(20), @days int, @resH int, @outcome varchar(20), @rating tinyint, @aiResp nvarchar(1500), @aiEdit bit;
DECLARE @r TABLE (ComplaintId int, TrackingNumber varchar(20));
DECLARE @sg TABLE (SuggestionId int);
DECLARE @edited nvarchar(1600);

WHILE @i <= @max
BEGIN
    SELECT @name = Name, @email = Email, @subject = Subject, @descr = Descr, @channel = Channel, @cat = Cat, @prio = Prio, @sent = Sent, @team = Team, @sla = Sla,
           @agent = Agent, @target = Target, @days = DaysAgo, @resH = ResHours, @outcome = Outcome, @rating = Rating, @aiResp = AiResponse, @aiEdit = AiEdited
    FROM @s WHERE n = @i;
    SET @catId = (SELECT CategoryId FROM dbo.Categories WHERE Name = @cat);
    SET @agentId = (SELECT UserId FROM dbo.Users WHERE Username = @agent);

    DELETE @r;
    INSERT @r EXEC dbo.usp_Complaint_Create @CustomerName = @name, @CustomerEmail = @email, @Subject = @subject, @Description = @descr,
                                            @Channel = @channel, @CategoryId = @catId, @Priority = @prio;
    SELECT @id = ComplaintId, @tracking = TrackingNumber FROM @r;
    IF @sent IS NOT NULL UPDATE dbo.Complaints SET Sentiment = @sent, SentimentScore = CASE @sent WHEN 'Negative' THEN -0.7 WHEN 'Neutral' THEN 0 ELSE 0.6 END WHERE ComplaintId = @id;

    IF @target <> 'New' EXEC dbo.usp_Complaint_Route @ComplaintId = @id, @TeamId = @team, @SlaHours = @sla, @ActorUserId = @uAdmin;
    IF @agentId IS NOT NULL EXEC dbo.usp_Complaint_Assign @ComplaintId = @id, @AssignedUserId = @agentId, @ActorUserId = @uSup;
    IF @target IN ('InProgress','PendingCustomer','Resolved','Closed','Escalated') EXEC dbo.usp_Complaint_Transition @id, 'InProgress', @agentId;
    IF @target = 'PendingCustomer' EXEC dbo.usp_Complaint_Transition @id, 'PendingCustomer', @agentId;
    IF @target = 'Escalated' EXEC dbo.usp_Complaint_Escalate @ComplaintId = @id, @Reason = N'Second lost parcel this year; customer requests manager involvement.', @ActorUserId = @agentId;

    -- AI-drafted reply that a supervisor approved (and optionally edited) and an agent sent: feeds the feedback loop.
    IF @aiResp IS NOT NULL
    BEGIN
        DELETE @sg;
        INSERT @sg EXEC dbo.usp_AiSuggestion_Create @ComplaintId = @id, @Type = 'Response', @Content = @aiResp, @Confidence = 0.86, @PromptVersion = 'response-v1';
        SELECT @sugId = SuggestionId FROM @sg;
        SET @edited = CASE WHEN @aiEdit = 1 THEN @aiResp + N' We have also updated your account notes.' END;   -- EXEC arguments cannot be expressions
        EXEC dbo.usp_AiSuggestion_Review @SuggestionId = @sugId, @Decision = 'Approved', @EditedContent = @edited, @ReviewerUserId = @uSup;
        EXEC dbo.usp_Communication_Add @ComplaintId = @id, @Direction = 'Outbound', @Channel = @channel, @Body = @aiResp, @AuthorUserId = @agentId, @AiSuggestionId = @sugId;
    END

    IF @target IN ('Resolved','Closed')
    BEGIN
        EXEC dbo.usp_Complaint_Resolve @ComplaintId = @id, @ResolutionSummary = N'Resolved to the customer''s satisfaction (sample data).', @ResolutionOutcome = @outcome, @ActorUserId = @agentId;
        IF @rating IS NOT NULL EXEC dbo.usp_Complaint_RecordSatisfaction @ComplaintId = @id, @Rating = @rating;
        IF @target = 'Closed' EXEC dbo.usp_Complaint_Transition @id, 'Closed', @uSup;
    END

    -- Back-date everything so the trend charts and SLA states look realistic.
    IF @days > 0
    BEGIN
        UPDATE dbo.Complaints SET CreatedAt = DATEADD(DAY, -@days, CreatedAt), UpdatedAt = DATEADD(DAY, -@days, UpdatedAt), SlaDueAt = DATEADD(DAY, -@days, SlaDueAt),
               ResolvedAt = CASE WHEN ResolvedAt IS NULL THEN NULL ELSE DATEADD(HOUR, @resH, DATEADD(DAY, -@days, CreatedAt)) END,
               ClosedAt = CASE WHEN ClosedAt IS NULL THEN NULL ELSE DATEADD(HOUR, @resH + 2, DATEADD(DAY, -@days, CreatedAt)) END
        WHERE ComplaintId = @id;
        UPDATE dbo.ComplaintEvents SET CreatedAt = DATEADD(DAY, -@days, CreatedAt) WHERE ComplaintId = @id;
        UPDATE dbo.Communications SET CreatedAt = DATEADD(DAY, -@days, CreatedAt) WHERE ComplaintId = @id;
        UPDATE dbo.AiSuggestions SET CreatedAt = DATEADD(DAY, -@days, CreatedAt), ReviewedAt = DATEADD(DAY, -@days, ReviewedAt), UsedAt = DATEADD(DAY, -@days, UsedAt) WHERE ComplaintId = @id;
        UPDATE dbo.AiFeedback SET CreatedAt = DATEADD(DAY, -@days, CreatedAt) WHERE ComplaintId = @id;
    END
    SET @i += 1;
END

-- A conversation example: customer wrote back on one in-progress complaint
DECLARE @conv int = (SELECT ComplaintId FROM dbo.Complaints WHERE Subject LIKE 'App crashes%');
DECLARE @uTech int = (SELECT UserId FROM dbo.Users WHERE Username = 'agent.tech');
EXEC dbo.usp_Communication_Add @ComplaintId = @conv, @Direction = 'Outbound', @Channel = 'Email', @Body = N'Hi Priya, we have reproduced the crash and a fix is in testing. Which phone model are you using?', @AuthorUserId = @uTech;
EXEC dbo.usp_Communication_Add @ComplaintId = @conv, @Direction = 'Inbound', @Channel = 'Email', @Body = N'Pixel 7, Android 14. Thanks for the quick reply!';
EXEC dbo.usp_Communication_Add @ComplaintId = @conv, @Direction = 'Internal', @Channel = 'Web', @Body = N'Looks like the regression from build 4.2.1 - linked to ENG ticket.', @AuthorUserId = @uTech;

-- Pending AI suggestions so the review panel is not empty on first start (marked as seed data in the model field of the log).
DECLARE @pend1 int = (SELECT ComplaintId FROM dbo.Complaints WHERE Subject LIKE 'Someone else accessed%'),
        @pend2 int = (SELECT ComplaintId FROM dbo.Complaints WHERE Subject LIKE 'Refund still not received%'),
        @priv int = (SELECT CategoryId FROM dbo.Categories WHERE Name = 'Privacy & Data'),
        @bill int = (SELECT CategoryId FROM dbo.Categories WHERE Name = 'Billing'),
        @log bigint;
DECLARE @lg TABLE (LogId bigint);
INSERT @lg EXEC dbo.usp_AiLog_Insert @ComplaintId = @pend1, @Operation = 'Analysis', @Model = 'seed-data', @PromptVersion = 'analysis-v1', @Outcome = 'Success', @DurationMs = 0;
SELECT @log = LogId FROM @lg;
DECLARE @a1 nvarchar(max) = N'{"categoryId":' + CAST(@priv AS nvarchar(10)) + N',"category":"Privacy & Data","sentiment":"Negative","sentimentScore":-0.6,"priority":"Critical","confidence":0.91,"summary":"Customer reports possible unauthorised account access from abroad.","rationale":"Potential account takeover is a security and privacy incident."}';
DECLARE @a2 nvarchar(max) = N'{"categoryId":' + CAST(@bill AS nvarchar(10)) + N',"category":"Billing","sentiment":"Negative","sentimentScore":-0.8,"priority":"High","confidence":0.88,"summary":"Approved refund outstanding for three weeks.","rationale":"Financial impact and rising frustration; long delay."}';
DECLARE @r1 nvarchar(max) = N'Dear Olivia, we are sorry your approved refund has not reached you. We have asked our payments team to trace it today and will update you within 24 hours with the exact status.';
DECLARE @p1 nvarchar(max) = N'1. Verify the refund transaction ID and its status in the payment gateway.' + CHAR(10) + N'2. If it failed, re-issue the refund to the original payment method.' + CHAR(10) + N'3. Confirm with the customer and offer a goodwill gesture per policy.';
EXEC dbo.usp_AiSuggestion_Create @ComplaintId = @pend1, @Type = 'Analysis', @Content = @a1, @Confidence = 0.91, @PromptVersion = 'analysis-v1', @AiLogId = @log;
EXEC dbo.usp_AiSuggestion_Create @ComplaintId = @pend2, @Type = 'Analysis', @Content = @a2, @Confidence = 0.88, @PromptVersion = 'analysis-v1', @AiLogId = @log;
EXEC dbo.usp_AiSuggestion_Create @ComplaintId = @pend2, @Type = 'Response', @Content = @r1, @Confidence = 0.8, @PromptVersion = 'response-v1', @AiLogId = @log;
EXEC dbo.usp_AiSuggestion_Create @ComplaintId = @pend2, @Type = 'ResolutionPath', @Content = @p1, @Confidence = 0.8, @PromptVersion = 'response-v1', @AiLogId = @log;

PRINT 'Sample data created. Login with admin / Passw0rd!Dev';
GO
