/*
    04 - Test verileri (isteğe bağlı): öğretim elemanının BIL101 dersine 6 öğrenci ve 4 konu
    Program SQL Server ile en az bir kez açıldıktan SONRA çalıştırılır; ders ve hesaplar o sırada oluşur.
    Öğrenciler uydurmadır ve Ornekler klasöründeki örnek kâğıtlarla aynıdır.
*/
USE [OptikSinav];
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

DECLARE @ders int, @kurum int, @hoca nvarchar(450);
SELECT TOP (1) @ders = [Id], @kurum = [InstitutionId] FROM [Courses] WHERE [Code] = N'BIL101' ORDER BY [Id];
SELECT @hoca = [Id] FROM [AspNetUsers] WHERE [UserName] = N'ogretmen';

IF @ders IS NULL OR @hoca IS NULL
    RAISERROR (N'BIL101 dersi veya ogretmen hesabı yok. Önce programı SQL Server ile bir kez açın.', 16, 1);
ELSE
BEGIN
    DECLARE @liste TABLE ([No] nvarchar(20) NOT NULL PRIMARY KEY, [Ad] nvarchar(100) NOT NULL);
    INSERT INTO @liste ([No], [Ad])
    VALUES (N'2026001', N'Ayşe Yılmaz'), (N'2026002', N'Mehmet Kaya'), (N'2026003', N'Burak Aydın'),
           (N'2026004', N'Selin Koç'), (N'2026006', N'Elif Şahin'), (N'2026010', N'Deniz Arslan');

    BEGIN TRANSACTION;

    INSERT INTO [Students] ([InstitutionId], [StudentNumber], [FullName], [CreatedAt])
    SELECT @kurum, l.[No], l.[Ad], SYSUTCDATETIME()
    FROM @liste AS l
    WHERE NOT EXISTS (SELECT 1 FROM [Students] AS s WHERE s.[StudentNumber] = l.[No] AND s.[InstitutionId] = @kurum);

    INSERT INTO [CourseStudents] ([CourseId], [StudentId], [OwnerId], [Section], [AddedAt])
    SELECT @ders, s.[Id], @hoca, N'A', SYSUTCDATETIME()
    FROM @liste AS l
    JOIN [Students] AS s ON s.[StudentNumber] = l.[No] AND s.[InstitutionId] = @kurum
    WHERE NOT EXISTS (SELECT 1 FROM [CourseStudents] AS c WHERE c.[CourseId] = @ders AND c.[StudentId] = s.[Id] AND c.[OwnerId] = @hoca);

    INSERT INTO [CourseTopics] ([CourseId], [OwnerId], [Name], [SortOrder])
    SELECT @ders, @hoca, k.[Ad], k.[Sira]
    FROM (VALUES (1, N'Değişkenler ve Veri Türleri'), (2, N'Karar Yapıları'), (3, N'Döngüler'), (4, N'Diziler')) AS k ([Sira], [Ad])
    WHERE NOT EXISTS (SELECT 1 FROM [CourseTopics] AS t WHERE t.[CourseId] = @ders AND t.[OwnerId] = @hoca AND t.[Name] = k.[Ad]);

    COMMIT TRANSACTION;
END;
GO
