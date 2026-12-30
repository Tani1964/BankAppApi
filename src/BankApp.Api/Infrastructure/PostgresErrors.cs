using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BankApp.Api.Infrastructure;

public static class PostgresErrors
{
    public static bool IsUniqueViolation(this DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    /// <summary>PostgreSQL text can't hold every character JSON can: the NUL character is refused.</summary>
    public static bool IsUnsupportedText(this Exception exception) =>
        (exception as PostgresException ?? exception.InnerException as PostgresException)?.SqlState
            is PostgresErrorCodes.CharacterNotInRepertoire or PostgresErrorCodes.UntranslatableCharacter;
}
