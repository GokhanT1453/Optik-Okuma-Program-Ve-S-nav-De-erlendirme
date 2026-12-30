/*
    05 - Kontrol sorguları: hiçbir şeyi değiştirmez, kayıtları gösterir
*/
USE [OptikSinav];
GO

-- Tablolar ve satır sayıları
SELECT t.[name] AS [Tablo], SUM(p.[rows]) AS [Satır]
FROM sys.tables AS t
JOIN sys.partitions AS p ON p.[object_id] = t.[object_id] AND p.[index_id] IN (0, 1)
GROUP BY t.[name]
ORDER BY t.[name];

-- Hesaplar ve rolleri (parola yerine özeti saklanır)
SELECT u.[UserName] AS [Kullanıcı], u.[FullName] AS [Ad Soyad], r.[Name] AS [Rol], i.[Name] AS [Kurum], u.[IsActive] AS [Etkin], u.[HasFirstPassword] AS [Şifresi geçici], LEFT(u.[PasswordHash], 12) + N'…' AS [Parola özeti]
FROM [AspNetUsers] AS u
LEFT JOIN [AspNetUserRoles] AS ur ON ur.[UserId] = u.[Id]
LEFT JOIN [AspNetRoles] AS r ON r.[Id] = ur.[RoleId]
LEFT JOIN [Institutions] AS i ON i.[Id] = u.[InstitutionId]
ORDER BY r.[Name], u.[UserName];

-- Son oturumlar: 15 dakika işlem yapılmazsa oturum kapanır
SELECT TOP (20) u.[UserName] AS [Kullanıcı], s.[CreatedAt] AS [Giriş (UTC)], s.[LastActivityAt] AS [Son işlem (UTC)], s.[EndedAt] AS [Bitiş (UTC)]
FROM [UserSessions] AS s
JOIN [AspNetUsers] AS u ON u.[Id] = s.[UserId]
ORDER BY s.[CreatedAt] DESC;

-- Dersler ve atanan öğretim elemanları
SELECT c.[Code] AS [Kod], c.[Name] AS [Ders], c.[Term] AS [Dönem], u.[FullName] AS [Atanan]
FROM [Courses] AS c
LEFT JOIN [CourseAssignments] AS a ON a.[CourseId] = c.[Id]
LEFT JOIN [AspNetUsers] AS u ON u.[Id] = a.[UserId]
ORDER BY c.[Code], u.[FullName];

-- Sınavlar ve durumları
SELECT e.[Id], e.[Title] AS [Sınav], e.[QuestionCount] AS [Soru],
       CASE e.[Status] WHEN 0 THEN N'Taslak' WHEN 1 THEN N'Anahtar Bekleniyor' WHEN 2 THEN N'Anahtar Onaylandı'
                       WHEN 3 THEN N'Okuma Devam Ediyor' WHEN 4 THEN N'Kontrol Bekliyor' WHEN 5 THEN N'Kesinleşti' END AS [Durum],
       (SELECT COUNT(*) FROM [StudentExamPapers] AS k WHERE k.[ExamId] = e.[Id]) AS [Kâğıt]
FROM [Exams] AS e
ORDER BY e.[Id];

-- Öğrenci sonuçları
SELECT e.[Title] AS [Sınav], s.[StudentNumber] AS [Numara], s.[FullName] AS [Öğrenci], n.[CorrectCount] AS [Doğru], n.[WrongCount] AS [Yanlış],
       n.[BlankCount] AS [Boş], n.[Net], n.[Score] AS [Puan], n.[IsFinal] AS [Kesin]
FROM [ExamResults] AS n
JOIN [StudentExamPapers] AS k ON k.[Id] = n.[PaperId]
JOIN [Exams] AS e ON e.[Id] = n.[ExamId]
LEFT JOIN [Students] AS s ON s.[Id] = k.[StudentId]
ORDER BY e.[Id], n.[Score] DESC, s.[StudentNumber];

-- Soru başarısı: doğru cevap sayısı ve yüzdesi (tek kitapçıklı sınavlarda)
SELECT e.[Title] AS [Sınav], c.[QuestionNumber] AS [Soru], COUNT(*) AS [Cevap], SUM(CASE WHEN c.[Evaluation] = 0 THEN 1 ELSE 0 END) AS [Doğru],
       CAST(100.0 * SUM(CASE WHEN c.[Evaluation] = 0 THEN 1 ELSE 0 END) / COUNT(*) AS decimal(5, 1)) AS [Yüzde]
FROM [StudentAnswers] AS c
JOIN [StudentExamPapers] AS k ON k.[Id] = c.[PaperId]
JOIN [Exams] AS e ON e.[Id] = k.[ExamId]
WHERE e.[BookletCount] = 1
GROUP BY e.[Id], e.[Title], c.[QuestionNumber]
ORDER BY e.[Id], c.[QuestionNumber];

-- Son işlemler
SELECT TOP (20) [CreatedAt] AS [Zaman (UTC)], [UserName] AS [Kullanıcı], [Action] AS [İşlem], [Details] AS [Ayrıntı]
FROM [AuditLogs]
ORDER BY [Id] DESC;
GO
