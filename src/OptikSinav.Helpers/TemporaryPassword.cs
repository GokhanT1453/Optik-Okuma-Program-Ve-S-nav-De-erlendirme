using System.Security.Cryptography;

namespace OptikSinav.Helpers;

/// <summary>
/// Yeni hesaba veya şifresini unutana verilen geçici şifre. Bir kez gösterilir, hiçbir yerde açık saklanmaz; sahibi ilk
/// girişte değiştirmek zorundadır.
/// </summary>
public static class TemporaryPassword
{
    public const int Length = 12;

    // Elle yazılacağı için birbirine benzeyenler (I, l, 1, O, 0) ve Türkçe klavyede zor bulunan işaretler yoktur.
    private const string Upper = "ABCDEFGHJKLMNPRSTUVYZ", Lower = "abcdefghjkmnprstuvyz", Digits = "23456789", Special = "!%*?_";

    public static string New(PasswordOwner owner)
    {
        while (true)
        {
            // Her türden en az bir karakter, kalanı hepsinden; sonra yerleri karıştırılır.
            var characters = (RandomNumberGenerator.GetString(Upper, 1) + RandomNumberGenerator.GetString(Lower, 1)
                + RandomNumberGenerator.GetString(Digits, 1) + RandomNumberGenerator.GetString(Special, 1)
                + RandomNumberGenerator.GetString(Upper + Lower + Digits + Special, Length - 4)).ToCharArray();
            RandomNumberGenerator.Shuffle<char>(characters);
            var password = new string(characters);
            if (PasswordRules.Problems(password, owner).Count == 0) return password; // içinde "234" gibi bir dizi çıkmış olabilir
        }
    }
}
