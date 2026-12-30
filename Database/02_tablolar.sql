/*
    02 - Tablolar, anahtarlar ve dizinler
    Programın veritabanı katmanından (OptikSinav.DAL, Entity Framework Core) üretilmiştir; program SQL Server'da ilk kez
    açıldığında da aynı tabloları oluşturur. Boş veritabanında bir kez çalıştırılır.
*/
USE [OptikSinav];
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.Exams') IS NOT NULL
BEGIN
    RAISERROR (N'Bu veritabanında tablolar zaten var; betik çalıştırılmadı.', 16, 1);
    SET NOEXEC ON;
END;
GO

CREATE TABLE [AspNetRoles] (
    [Id] nvarchar(450) NOT NULL,
    [Name] nvarchar(256) NULL,
    [NormalizedName] nvarchar(256) NULL,
    [ConcurrencyStamp] nvarchar(max) NULL,
    CONSTRAINT [PK_AspNetRoles] PRIMARY KEY ([Id])
);
GO


CREATE TABLE [AuditLogs] (
    [Id] bigint NOT NULL IDENTITY,
    [InstitutionId] int NULL,
    [UserId] nvarchar(450) NULL,
    [UserName] nvarchar(256) NOT NULL,
    [Action] nvarchar(100) NOT NULL,
    [EntityName] nvarchar(100) NOT NULL,
    [EntityId] nvarchar(50) NULL,
    [Details] nvarchar(2000) NULL,
    [IpAddress] nvarchar(64) NULL,
    [CreatedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_AuditLogs] PRIMARY KEY ([Id])
);
GO


CREATE TABLE [Departments] (
    [Id] int NOT NULL IDENTITY,
    [University] nvarchar(150) NOT NULL,
    [Name] nvarchar(150) NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_Departments] PRIMARY KEY ([Id])
);
GO


CREATE TABLE [Institutions] (
    [Id] int NOT NULL IDENTITY,
    [Name] nvarchar(150) NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_Institutions] PRIMARY KEY ([Id])
);
GO


CREATE TABLE [MailSettings] (
    [Id] int NOT NULL,
    [Host] nvarchar(200) NOT NULL,
    [Port] int NOT NULL,
    [Account] nvarchar(256) NOT NULL,
    [ProtectedPassword] nvarchar(2000) NOT NULL,
    [SiteAddress] nvarchar(300) NOT NULL,
    [UpdatedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_MailSettings] PRIMARY KEY ([Id])
);
GO


CREATE TABLE [ScanRecords] (
    [Id] bigint NOT NULL IDENTITY,
    [ExamId] int NOT NULL,
    [PaperId] int NULL,
    [AnswerKeyId] int NULL,
    [Kind] int NOT NULL,
    [Source] int NOT NULL,
    [RawData] nvarchar(1000) NOT NULL,
    [Confidence] float NULL,
    [ImagePath] nvarchar(300) NULL,
    [CreatedAt] datetime2 NOT NULL,
    [CreatedById] nvarchar(450) NULL,
    CONSTRAINT [PK_ScanRecords] PRIMARY KEY ([Id])
);
GO


CREATE TABLE [AspNetRoleClaims] (
    [Id] int NOT NULL IDENTITY,
    [RoleId] nvarchar(450) NOT NULL,
    [ClaimType] nvarchar(max) NULL,
    [ClaimValue] nvarchar(max) NULL,
    CONSTRAINT [PK_AspNetRoleClaims] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_AspNetRoleClaims_AspNetRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [AspNetRoles] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [Courses] (
    [Id] int NOT NULL IDENTITY,
    [Code] nvarchar(20) NOT NULL,
    [Name] nvarchar(150) NOT NULL,
    [Term] nvarchar(30) NOT NULL,
    [Description] nvarchar(500) NULL,
    [InstitutionId] int NULL,
    [DepartmentId] int NULL,
    [CreatedAt] datetime2 NOT NULL,
    [CreatedById] nvarchar(450) NULL,
    CONSTRAINT [PK_Courses] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Courses_Departments_DepartmentId] FOREIGN KEY ([DepartmentId]) REFERENCES [Departments] ([Id]) ON DELETE NO ACTION,
    CONSTRAINT [FK_Courses_Institutions_InstitutionId] FOREIGN KEY ([InstitutionId]) REFERENCES [Institutions] ([Id]) ON DELETE NO ACTION
);
GO


CREATE TABLE [FormTemplates] (
    [Id] int NOT NULL IDENTITY,
    [InstitutionId] int NULL,
    [Name] nvarchar(120) NOT NULL,
    [Description] nvarchar(500) NULL,
    [TemplateJson] nvarchar(max) NOT NULL,
    [ImagePath] nvarchar(300) NOT NULL,
    [QuestionCount] int NOT NULL,
    [OptionCount] int NOT NULL,
    [IsActive] bit NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedById] nvarchar(450) NULL,
    CONSTRAINT [PK_FormTemplates] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_FormTemplates_Institutions_InstitutionId] FOREIGN KEY ([InstitutionId]) REFERENCES [Institutions] ([Id]) ON DELETE NO ACTION
);
GO


CREATE TABLE [Students] (
    [Id] int NOT NULL IDENTITY,
    [InstitutionId] int NULL,
    [StudentNumber] nvarchar(20) NOT NULL,
    [FullName] nvarchar(100) NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_Students] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Students_Institutions_InstitutionId] FOREIGN KEY ([InstitutionId]) REFERENCES [Institutions] ([Id]) ON DELETE NO ACTION
);
GO


CREATE TABLE [CourseTopics] (
    [Id] int NOT NULL IDENTITY,
    [CourseId] int NOT NULL,
    [OwnerId] nvarchar(450) NULL,
    [Name] nvarchar(150) NOT NULL,
    [SortOrder] int NOT NULL,
    CONSTRAINT [PK_CourseTopics] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_CourseTopics_Courses_CourseId] FOREIGN KEY ([CourseId]) REFERENCES [Courses] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [Exams] (
    [Id] int NOT NULL IDENTITY,
    [CourseId] int NOT NULL,
    [Title] nvarchar(400) NOT NULL,
    [ExamType] int NOT NULL,
    [Sequence] int NULL,
    [TitleNote] nvarchar(60) NULL,
    [ExamDate] datetime2 NOT NULL,
    [OptionCount] int NOT NULL,
    [QuestionCount] int NULL,
    [TotalPoints] float NOT NULL,
    [ScoringMethod] int NOT NULL,
    [BookletCount] int NOT NULL DEFAULT 1,
    [BookletOrder] nvarchar(3000) NULL,
    [CancelRule] int NOT NULL,
    [SheetType] int NOT NULL,
    [FreeformMapJson] nvarchar(max) NULL,
    [FormTemplateId] int NULL,
    [Status] int NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [CreatedById] nvarchar(450) NULL,
    [FinalizedAt] datetime2 NULL,
    [FinalizedById] nvarchar(450) NULL,
    [Version] uniqueidentifier NOT NULL,
    CONSTRAINT [PK_Exams] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Exams_Courses_CourseId] FOREIGN KEY ([CourseId]) REFERENCES [Courses] ([Id]) ON DELETE NO ACTION,
    CONSTRAINT [FK_Exams_FormTemplates_FormTemplateId] FOREIGN KEY ([FormTemplateId]) REFERENCES [FormTemplates] ([Id]) ON DELETE NO ACTION
);
GO


CREATE TABLE [AspNetUsers] (
    [Id] nvarchar(450) NOT NULL,
    [FullName] nvarchar(100) NOT NULL,
    [IsActive] bit NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [LastLoginAt] datetime2 NULL,
    [BirthYear] int NULL,
    [StudentId] int NULL,
    [InstitutionId] int NULL,
    [RequestedInstitutionId] int NULL,
    [HostInstitutionId] int NULL,
    [HasFirstPassword] bit NOT NULL,
    [UserName] nvarchar(256) NULL,
    [NormalizedUserName] nvarchar(256) NULL,
    [Email] nvarchar(256) NULL,
    [NormalizedEmail] nvarchar(256) NULL,
    [EmailConfirmed] bit NOT NULL,
    [PasswordHash] nvarchar(max) NULL,
    [SecurityStamp] nvarchar(max) NULL,
    [ConcurrencyStamp] nvarchar(max) NULL,
    [PhoneNumber] nvarchar(max) NULL,
    [PhoneNumberConfirmed] bit NOT NULL,
    [TwoFactorEnabled] bit NOT NULL,
    [LockoutEnd] datetimeoffset NULL,
    [LockoutEnabled] bit NOT NULL,
    [AccessFailedCount] int NOT NULL,
    CONSTRAINT [PK_AspNetUsers] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_AspNetUsers_Institutions_InstitutionId] FOREIGN KEY ([InstitutionId]) REFERENCES [Institutions] ([Id]) ON DELETE NO ACTION,
    CONSTRAINT [FK_AspNetUsers_Students_StudentId] FOREIGN KEY ([StudentId]) REFERENCES [Students] ([Id]) ON DELETE NO ACTION
);
GO


CREATE TABLE [CourseStudents] (
    [Id] int NOT NULL IDENTITY,
    [CourseId] int NOT NULL,
    [StudentId] int NOT NULL,
    [OwnerId] nvarchar(450) NULL,
    [Section] nvarchar(20) NULL,
    [AddedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_CourseStudents] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_CourseStudents_Courses_CourseId] FOREIGN KEY ([CourseId]) REFERENCES [Courses] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_CourseStudents_Students_StudentId] FOREIGN KEY ([StudentId]) REFERENCES [Students] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [AnswerKeys] (
    [Id] int NOT NULL IDENTITY,
    [ExamId] int NOT NULL,
    [Version] int NOT NULL,
    [Booklet] nvarchar(1) NOT NULL DEFAULT N'A',
    [Answers] nvarchar(500) NOT NULL,
    [IsApproved] bit NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [CreatedById] nvarchar(450) NULL,
    [ApprovedAt] datetime2 NULL,
    [ApprovedById] nvarchar(450) NULL,
    CONSTRAINT [PK_AnswerKeys] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_AnswerKeys_Exams_ExamId] FOREIGN KEY ([ExamId]) REFERENCES [Exams] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [ExamQuestions] (
    [Id] int NOT NULL IDENTITY,
    [ExamId] int NOT NULL,
    [Booklet] nvarchar(1) NOT NULL DEFAULT N'A',
    [Number] int NOT NULL,
    [CorrectOption] nvarchar(1) NOT NULL,
    [Points] float NOT NULL,
    [IsCancelled] bit NOT NULL,
    [LearningOutcome] nvarchar(20) NULL,
    CONSTRAINT [PK_ExamQuestions] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_ExamQuestions_Exams_ExamId] FOREIGN KEY ([ExamId]) REFERENCES [Exams] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [ExamQuestionTopics] (
    [Id] int NOT NULL IDENTITY,
    [ExamId] int NOT NULL,
    [QuestionNumber] int NOT NULL,
    [TopicId] int NOT NULL,
    CONSTRAINT [PK_ExamQuestionTopics] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_ExamQuestionTopics_CourseTopics_TopicId] FOREIGN KEY ([TopicId]) REFERENCES [CourseTopics] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_ExamQuestionTopics_Exams_ExamId] FOREIGN KEY ([ExamId]) REFERENCES [Exams] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [StudentExamPapers] (
    [Id] int NOT NULL IDENTITY,
    [ExamId] int NOT NULL,
    [StudentId] int NULL,
    [ReadStudentNumber] nvarchar(20) NULL,
    [ReadStudentName] nvarchar(100) NULL,
    [Booklet] nvarchar(1) NULL,
    [SourceHash] nvarchar(64) NULL,
    [RawAnswers] nvarchar(500) NOT NULL,
    [Status] int NOT NULL,
    [ReviewReason] nvarchar(500) NULL,
    [ScannedAt] datetime2 NOT NULL,
    [ScannedById] nvarchar(450) NULL,
    [ReviewedAt] datetime2 NULL,
    [ReviewedById] nvarchar(450) NULL,
    CONSTRAINT [PK_StudentExamPapers] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_StudentExamPapers_Exams_ExamId] FOREIGN KEY ([ExamId]) REFERENCES [Exams] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_StudentExamPapers_Students_StudentId] FOREIGN KEY ([StudentId]) REFERENCES [Students] ([Id]) ON DELETE SET NULL
);
GO


CREATE TABLE [WordPapers] (
    [ExamId] int NOT NULL,
    [ContentJson] nvarchar(max) NOT NULL,
    [PicksJson] nvarchar(max) NOT NULL,
    [Columns] int NOT NULL,
    [PrintedRevision] nvarchar(8) NULL,
    [UpdatedAt] datetime2 NOT NULL,
    [Version] uniqueidentifier NOT NULL,
    CONSTRAINT [PK_WordPapers] PRIMARY KEY ([ExamId]),
    CONSTRAINT [FK_WordPapers_Exams_ExamId] FOREIGN KEY ([ExamId]) REFERENCES [Exams] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [AspNetUserClaims] (
    [Id] int NOT NULL IDENTITY,
    [UserId] nvarchar(450) NOT NULL,
    [ClaimType] nvarchar(max) NULL,
    [ClaimValue] nvarchar(max) NULL,
    CONSTRAINT [PK_AspNetUserClaims] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_AspNetUserClaims_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [AspNetUserLogins] (
    [LoginProvider] nvarchar(450) NOT NULL,
    [ProviderKey] nvarchar(450) NOT NULL,
    [ProviderDisplayName] nvarchar(max) NULL,
    [UserId] nvarchar(450) NOT NULL,
    CONSTRAINT [PK_AspNetUserLogins] PRIMARY KEY ([LoginProvider], [ProviderKey]),
    CONSTRAINT [FK_AspNetUserLogins_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [AspNetUserRoles] (
    [UserId] nvarchar(450) NOT NULL,
    [RoleId] nvarchar(450) NOT NULL,
    CONSTRAINT [PK_AspNetUserRoles] PRIMARY KEY ([UserId], [RoleId]),
    CONSTRAINT [FK_AspNetUserRoles_AspNetRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [AspNetRoles] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_AspNetUserRoles_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [AspNetUserTokens] (
    [UserId] nvarchar(450) NOT NULL,
    [LoginProvider] nvarchar(450) NOT NULL,
    [Name] nvarchar(450) NOT NULL,
    [Value] nvarchar(max) NULL,
    CONSTRAINT [PK_AspNetUserTokens] PRIMARY KEY ([UserId], [LoginProvider], [Name]),
    CONSTRAINT [FK_AspNetUserTokens_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [CourseAssignments] (
    [Id] int NOT NULL IDENTITY,
    [CourseId] int NOT NULL,
    [UserId] nvarchar(450) NOT NULL,
    [AssignedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_CourseAssignments] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_CourseAssignments_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_CourseAssignments_Courses_CourseId] FOREIGN KEY ([CourseId]) REFERENCES [Courses] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [PasswordHistory] (
    [Id] bigint NOT NULL IDENTITY,
    [UserId] nvarchar(450) NOT NULL,
    [PasswordHash] nvarchar(500) NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_PasswordHistory] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_PasswordHistory_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [PasswordResetRequests] (
    [Id] bigint NOT NULL IDENTITY,
    [UserId] nvarchar(450) NULL,
    [TokenHash] nvarchar(64) NULL,
    [IpAddress] nvarchar(64) NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [ExpiresAt] datetime2 NOT NULL,
    [UsedAt] datetime2 NULL,
    [CancelledAt] datetime2 NULL,
    CONSTRAINT [PK_PasswordResetRequests] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_PasswordResetRequests_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [UserSessions] (
    [Id] nvarchar(32) NOT NULL,
    [UserId] nvarchar(450) NOT NULL,
    [Kind] int NOT NULL,
    [IpAddress] nvarchar(64) NULL,
    [CreatedAt] datetime2 NOT NULL,
    [LastActivityAt] datetime2 NOT NULL,
    [EndedAt] datetime2 NULL,
    [EndReason] int NULL,
    CONSTRAINT [PK_UserSessions] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_UserSessions_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [ExamResults] (
    [Id] int NOT NULL IDENTITY,
    [PaperId] int NOT NULL,
    [ExamId] int NOT NULL,
    [CorrectCount] int NOT NULL,
    [WrongCount] int NOT NULL,
    [BlankCount] int NOT NULL,
    [Net] float NOT NULL,
    [Score] float NOT NULL,
    [IsFinal] bit NOT NULL,
    [CalculatedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_ExamResults] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_ExamResults_StudentExamPapers_PaperId] FOREIGN KEY ([PaperId]) REFERENCES [StudentExamPapers] ([Id]) ON DELETE CASCADE
);
GO


CREATE TABLE [StudentAnswers] (
    [Id] bigint NOT NULL IDENTITY,
    [PaperId] int NOT NULL,
    [QuestionNumber] int NOT NULL,
    [GivenOption] nvarchar(1) NULL,
    [CorrectOption] nvarchar(1) NOT NULL,
    [Evaluation] int NOT NULL,
    CONSTRAINT [PK_StudentAnswers] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_StudentAnswers_StudentExamPapers_PaperId] FOREIGN KEY ([PaperId]) REFERENCES [StudentExamPapers] ([Id]) ON DELETE CASCADE
);
GO


CREATE UNIQUE INDEX [IX_AnswerKeys_ExamId_Version] ON [AnswerKeys] ([ExamId], [Version]);
GO


CREATE INDEX [IX_AspNetRoleClaims_RoleId] ON [AspNetRoleClaims] ([RoleId]);
GO


CREATE UNIQUE INDEX [RoleNameIndex] ON [AspNetRoles] ([NormalizedName]) WHERE [NormalizedName] IS NOT NULL;
GO


CREATE INDEX [IX_AspNetUserClaims_UserId] ON [AspNetUserClaims] ([UserId]);
GO


CREATE INDEX [IX_AspNetUserLogins_UserId] ON [AspNetUserLogins] ([UserId]);
GO


CREATE INDEX [IX_AspNetUserRoles_RoleId] ON [AspNetUserRoles] ([RoleId]);
GO


CREATE INDEX [EmailIndex] ON [AspNetUsers] ([NormalizedEmail]);
GO


CREATE INDEX [IX_AspNetUsers_InstitutionId] ON [AspNetUsers] ([InstitutionId]);
GO


CREATE INDEX [IX_AspNetUsers_RequestedInstitutionId] ON [AspNetUsers] ([RequestedInstitutionId]);
GO


CREATE UNIQUE INDEX [IX_AspNetUsers_StudentId] ON [AspNetUsers] ([StudentId]) WHERE [StudentId] IS NOT NULL;
GO


CREATE UNIQUE INDEX [UserNameIndex] ON [AspNetUsers] ([NormalizedUserName]) WHERE [NormalizedUserName] IS NOT NULL;
GO


CREATE INDEX [IX_AuditLogs_CreatedAt] ON [AuditLogs] ([CreatedAt]);
GO


CREATE INDEX [IX_AuditLogs_InstitutionId] ON [AuditLogs] ([InstitutionId]);
GO


CREATE UNIQUE INDEX [IX_CourseAssignments_CourseId_UserId] ON [CourseAssignments] ([CourseId], [UserId]);
GO


CREATE INDEX [IX_CourseAssignments_UserId] ON [CourseAssignments] ([UserId]);
GO


CREATE UNIQUE INDEX [IX_Courses_Code_Term_DepartmentId] ON [Courses] ([Code], [Term], [DepartmentId]) WHERE [DepartmentId] IS NOT NULL;
GO


CREATE INDEX [IX_Courses_DepartmentId] ON [Courses] ([DepartmentId]);
GO


CREATE INDEX [IX_Courses_InstitutionId] ON [Courses] ([InstitutionId]);
GO


CREATE UNIQUE INDEX [IX_CourseStudents_CourseId_StudentId_OwnerId] ON [CourseStudents] ([CourseId], [StudentId], [OwnerId]) WHERE [OwnerId] IS NOT NULL;
GO


CREATE INDEX [IX_CourseStudents_StudentId] ON [CourseStudents] ([StudentId]);
GO


CREATE INDEX [IX_CourseTopics_CourseId_SortOrder] ON [CourseTopics] ([CourseId], [SortOrder]);
GO


CREATE UNIQUE INDEX [IX_Departments_University_Name] ON [Departments] ([University], [Name]);
GO


CREATE UNIQUE INDEX [IX_ExamQuestions_ExamId_Booklet_Number] ON [ExamQuestions] ([ExamId], [Booklet], [Number]);
GO


CREATE UNIQUE INDEX [IX_ExamQuestionTopics_ExamId_QuestionNumber] ON [ExamQuestionTopics] ([ExamId], [QuestionNumber]);
GO


CREATE INDEX [IX_ExamQuestionTopics_TopicId] ON [ExamQuestionTopics] ([TopicId]);
GO


CREATE INDEX [IX_ExamResults_ExamId] ON [ExamResults] ([ExamId]);
GO


CREATE UNIQUE INDEX [IX_ExamResults_PaperId] ON [ExamResults] ([PaperId]);
GO


CREATE INDEX [IX_Exams_CourseId] ON [Exams] ([CourseId]);
GO


CREATE INDEX [IX_Exams_FormTemplateId] ON [Exams] ([FormTemplateId]);
GO


CREATE INDEX [IX_Exams_Status] ON [Exams] ([Status]);
GO


CREATE INDEX [IX_FormTemplates_InstitutionId] ON [FormTemplates] ([InstitutionId]);
GO


CREATE INDEX [IX_FormTemplates_Name] ON [FormTemplates] ([Name]);
GO


CREATE UNIQUE INDEX [IX_Institutions_Name] ON [Institutions] ([Name]);
GO


CREATE INDEX [IX_PasswordHistory_UserId] ON [PasswordHistory] ([UserId]);
GO


CREATE INDEX [IX_PasswordResetRequests_IpAddress_CreatedAt] ON [PasswordResetRequests] ([IpAddress], [CreatedAt]);
GO


CREATE INDEX [IX_PasswordResetRequests_TokenHash] ON [PasswordResetRequests] ([TokenHash]);
GO


CREATE INDEX [IX_PasswordResetRequests_UserId_CreatedAt] ON [PasswordResetRequests] ([UserId], [CreatedAt]);
GO


CREATE INDEX [IX_ScanRecords_ExamId] ON [ScanRecords] ([ExamId]);
GO


CREATE UNIQUE INDEX [IX_StudentAnswers_PaperId_QuestionNumber] ON [StudentAnswers] ([PaperId], [QuestionNumber]);
GO


CREATE INDEX [IX_StudentExamPapers_ExamId_ReadStudentNumber] ON [StudentExamPapers] ([ExamId], [ReadStudentNumber]);
GO


CREATE INDEX [IX_StudentExamPapers_ExamId_Status] ON [StudentExamPapers] ([ExamId], [Status]);
GO


CREATE INDEX [IX_StudentExamPapers_StudentId] ON [StudentExamPapers] ([StudentId]);
GO


CREATE UNIQUE INDEX [IX_Students_InstitutionId_StudentNumber] ON [Students] ([InstitutionId], [StudentNumber]) WHERE [InstitutionId] IS NOT NULL;
GO


CREATE INDEX [IX_UserSessions_LastActivityAt] ON [UserSessions] ([LastActivityAt]);
GO


CREATE INDEX [IX_UserSessions_UserId] ON [UserSessions] ([UserId]);
GO

-- Programın sürüm kaydı: tabloların hazır olduğunu bilsin, yeniden oluşturmaya çalışmasın.
CREATE TABLE [__EFMigrationsHistory] (
    [MigrationId] nvarchar(150) NOT NULL,
    [ProductVersion] nvarchar(32) NOT NULL,
    CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
);
GO

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES
    (N'20261129141621_InitialCreate', N'10.0.16'),
    (N'20261130191608_SerbestSinavKagidi', N'10.0.16'),
    (N'20261215200153_OptikSablonlari', N'10.0.16'),
    (N'20261222204811_BolumKonuVeSoruGruplari', N'10.0.16'),
    (N'20261225221139_KitapcikVeSoruIptali', N'10.0.16'),
    (N'20261227161508_OgrenciListesiVeHesabi', N'10.0.16'),
    (N'20261229150552_KurumVeSahiplik', N'10.0.16'),
    (N'20261229170328_WordKagidi', N'10.0.16'),
    (N'20261230130749_SifreVeOturumKurallari', N'10.0.16');
GO

SET NOEXEC OFF;
GO
