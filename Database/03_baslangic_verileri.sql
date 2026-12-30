/*
    03 - Başlangıç verileri: roller ve kurum
    Giriş hesapları burada yoktur. Hesapları program ilk açılışında ekler ve parolanın kendisini değil özetini (PBKDF2, her
    hesaba ayrı salt) kaydeder; BIL101 dersini de o oluşturur.
    Betik yeniden çalıştırılırsa var olan kayıtları çoğaltmaz.
*/
USE [OptikSinav];
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

INSERT INTO [AspNetRoles] ([Id], [Name], [NormalizedName], [ConcurrencyStamp])
SELECT CONVERT(nvarchar(450), NEWID()), r.[Name], r.[NormalizedName], CONVERT(nvarchar(450), NEWID())
FROM (VALUES (N'Yonetici', N'YONETICI'), (N'OgretimElemani', N'OGRETIMELEMANI'), (N'KontrolGorevlisi', N'KONTROLGOREVLISI'),
             (N'Ogrenci', N'OGRENCI'), (N'RaporIzleyici', N'RAPORIZLEYICI')) AS r ([Name], [NormalizedName])
WHERE NOT EXISTS (SELECT 1 FROM [AspNetRoles] AS v WHERE v.[NormalizedName] = r.[NormalizedName]);
GO

INSERT INTO [Institutions] ([Name], [CreatedAt])
SELECT N'Demo Üniversitesi', SYSUTCDATETIME()
WHERE NOT EXISTS (SELECT 1 FROM [Institutions]);
GO
