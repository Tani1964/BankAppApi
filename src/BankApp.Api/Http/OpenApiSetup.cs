using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace BankApp.Api.Http;

public static class OpenApiSetup
{
    private const string Scheme = "Bearer";

    public static void Configure(OpenApiOptions options)
    {
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info.Title = "BankApp API";
            document.Info.Version = "v1";
            document.Info.Description =
                "A simulated bank with a double-entry ledger. No real money or payment system is involved.";
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes[Scheme] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "The accessToken from POST /api/v1/auth/login."
            };
            return Task.CompletedTask;
        });

        // Only show the padlock on endpoints that really need a login.
        options.AddOperationTransformer((operation, context, _) =>
        {
            var metadata = context.Description.ActionDescriptor.EndpointMetadata;
            operation.Responses ??= [];
            operation.Responses.TryAdd("429", new OpenApiResponse { Description = "Too many requests" });
            if (metadata.OfType<IAuthorizeData>().Any(a => a.Roles != null))
            {
                operation.Responses.TryAdd("403", new OpenApiResponse { Description = "Needs a staff role" });
            }

            if (!metadata.OfType<IAllowAnonymous>().Any())
            {
                operation.Responses.TryAdd("401", new OpenApiResponse { Description = "Not logged in, or the session has ended" });
                operation.Security ??= [];
                operation.Security.Add(new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference(Scheme, context.Document)] = []
                });
            }

            return Task.CompletedTask;
        });
    }
}
