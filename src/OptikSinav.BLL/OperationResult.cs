namespace OptikSinav.BLL;

public enum ResultKind { Success, Warning, Error }

/// <summary>Bir işlemin sonucu ve kullanıcıya gösterilecek mesajı.</summary>
public sealed record OperationResult(ResultKind Kind, string Message, int? EntityId = null)
{
    public bool Succeeded => Kind != ResultKind.Error;
    public static OperationResult Ok(string message, int? id = null) => new(ResultKind.Success, message, id);
    public static OperationResult Warn(string message, int? id = null) => new(ResultKind.Warning, message, id);
    public static OperationResult Fail(string message) => new(ResultKind.Error, message);
}

/// <summary>Formdaki bir alanın hatası.</summary>
/// <param name="Field">Alanın adı; hata tek bir alana ait değilse boş.</param>
public sealed record FieldError(string Field, string Message);

/// <summary>Formdan gelen bir kaydın sonucu: Errors doluysa hiçbir şey kaydedilmemiştir ve Result null'dır.</summary>
public sealed record SaveResult(OperationResult? Result, IReadOnlyList<FieldError> Errors)
{
    public static implicit operator SaveResult(OperationResult result) => new(result, []);
    public static SaveResult Invalid(IReadOnlyList<FieldError> errors) => new(null, errors);
}
