namespace Dictatia.Api.Shared.Application;

public sealed record CoordinatedCreateResult(Guid? Id, Dictionary<string, string[]> Errors, string? ConflictCode = null);
