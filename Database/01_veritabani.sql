/*
    01 - Veritabanı
    Betikler SQL Server Management Studio'da numara sırasıyla çalıştırılır.
    Betikler isteğe bağlıdır: program SQL Server ile ilk açıldığında veritabanını ve tabloları kendisi de oluşturur.
*/
IF DB_ID(N'OptikSinav') IS NULL
    CREATE DATABASE [OptikSinav];
GO
