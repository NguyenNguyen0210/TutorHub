using System.Reflection;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;
using TutorHub.Api.Idempotency;

namespace TutorHub.Api.OpenApi;

internal static class SwaggerExtensions
{
    internal static void AddPresentationSwagger(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(c =>
        {
            c.OperationFilter<IdempotencyHeaderFilter>();
            c.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "TutorHub API",
                Version = "v1",
                Description = "Backend REST API for TutorHub Tutor Matching Platform"
            });

            // Prevent duplicate schema ID conflicts across vertical slice DTOs
            c.CustomSchemaIds(type => type.ToString().Replace("+", "."));

            // Resolve conflicting actions with identical path/method (e.g. multipart vs json endpoints)
            c.ResolveConflictingActions(apiDescriptions => apiDescriptions.First());

            // Configure HTTP Bearer JWT Authentication
            c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Name = "Authorization",
                Type = SecuritySchemeType.Http,
                Scheme = "Bearer",
                BearerFormat = "JWT",
                In = ParameterLocation.Header,
                Description = "Nhập JWT Access Token của bạn vào đây (Swagger sẽ tự động đính kèm 'Bearer ' phía trước)."
            });

            c.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                {
                    new OpenApiSecurityScheme
                    {
                        Reference = new OpenApiReference
                        {
                            Type = ReferenceType.SecurityScheme,
                            Id = "Bearer"
                        }
                    },
                    Array.Empty<string>()
                }
            });

            // Include XML comments documentation
            var xmlFilename = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
            var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFilename);
            if (File.Exists(xmlPath))
            {
                c.IncludeXmlComments(xmlPath);
            }
        });
    }

    internal static void UseDevelopmentSwagger(this WebApplication app)
    {
        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "TutorHub API v1"));
        }
    }
}

internal sealed class IdempotencyHeaderFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (!context.ApiDescription.ActionDescriptor.EndpointMetadata.OfType<IdempotentAttribute>().Any())
            return;

        operation.Parameters.Add(new OpenApiParameter
        {
            Name = IdempotentAttribute.IdempotencyKeyHeader,
            In = ParameterLocation.Header,
            Required = true,
            Schema = new OpenApiSchema { Type = "string", MinLength = 1, MaxLength = 128 }
        });
    }
}
