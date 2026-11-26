using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace MachiningMonitor.Service;

/// <summary>Describes the existing HTTP API for Swagger UI.</summary>
public static class ApiSwagger
{

    /// <summary>
    /// Configures the OpenAPI document and API-key security declarations for the service endpoints.
    /// </summary>
    public static void Configure(OpenApiOptions options)
    {
        options.AddDocumentTransformer((document, context, token) =>
        {
            document.Info.Title = "MachiningMonitor API";
            document.Info.Version = "6";
            document.Info.Description = "Requests are acknowledged after durable local storage. A queued message has not yet been confirmed in SQL Server. Development only. [Example console](../docs/console).";
            document.Components ??= new();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes["ApiKey"] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Name = "X-Api-Key",
                Description = "Enter the configured API key. Machine scopes and permissions still apply."
            };
            return Task.CompletedTask;
        });
        options.AddOperationTransformer((operation, context, token) =>
        {
            var path = context.Description.RelativePath ?? "";
            var tag = path.StartsWith("health/") ? "Health" :
                path.Contains("/contexts") ? "Contexts" : path.Contains("/events") ? "Events" :
                path.Contains("/messages") ? "Delivery receipts" : path.Contains("/drivers") ? "Drivers" : "Recording";
            operation.Tags = new HashSet<OpenApiTagReference> { new(tag, context.Document) };
            if (path != "health/live")
                operation.Security = [new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference("ApiKey", context.Document)] = []
                }];
            return Task.CompletedTask;
        });
    }
}
