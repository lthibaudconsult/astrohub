// Licensed under the Mozilla Public License 2.0.
using System.Text.Json;
using AstroHub.Sequencer.Execution;

namespace AstroHub.Server;

/// <summary>Réponses d'erreur de l'API : ProblemDetails avec <c>code</c> et <c>args</c> pour que le client traduise.</summary>
public static class ApiErrors
{
    public static IResult From(Exception ex) => ex switch
    {
        UserException u => Problem(u.Message, 409, u.Code, u.Args),
        JsonException j => Problem(j.Message, 400, MessageCodes.ErrorInvalidJson, new Dictionary<string, object?> { ["error"] = j.Message }),
        _ => Problem(ex.Message, 409, null, null),
    };

    public static IResult EmptyBody() => Problem("empty body", 400, MessageCodes.ErrorEmptyBody, null);

    public static IResult Problem(string detail, int status, string? code, IReadOnlyDictionary<string, object?>? args) =>
        Results.Problem(detail, statusCode: status, extensions: code is null ? null : new Dictionary<string, object?>
        {
            ["code"] = code,
            ["args"] = args,
        });
}
