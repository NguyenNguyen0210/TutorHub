using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using TutorHub.Api;
using TutorHub.Application;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Domain.Entities;
using TutorHub.Infrastructure;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.ArchitectureTests;

public class DependencyRulesTests
{
    private static readonly System.Reflection.Assembly DomainAssembly = typeof(User).Assembly;
    private static readonly System.Reflection.Assembly ApplicationAssembly = typeof(ApplicationServiceCollectionExtensions).Assembly;
    private static readonly System.Reflection.Assembly InfrastructureAssembly = typeof(InfrastructureServiceCollectionExtensions).Assembly;
    private static readonly System.Reflection.Assembly ApiAssembly = typeof(Program).Assembly;

    [Fact]
    public void Domain_ShouldNotDependOn_OuterLayers_AspNetCore_Or_Serilog()
    {
        var referencedNames = DomainAssembly.GetReferencedAssemblies()
            .Select(a => a.Name!)
            .ToList();

        referencedNames.Should().NotContain(name =>
            name == ApplicationAssembly.GetName().Name ||
            name == InfrastructureAssembly.GetName().Name ||
            name == ApiAssembly.GetName().Name ||
            name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) ||
            name.StartsWith("Serilog", StringComparison.Ordinal));
    }

    [Fact]
    public void Application_ShouldNotDependOn_Infrastructure_Api_Or_Serilog()
    {
        var referencedNames = ApplicationAssembly.GetReferencedAssemblies()
            .Select(a => a.Name!)
            .ToList();

        referencedNames.Should().NotContain(name =>
            name == InfrastructureAssembly.GetName().Name ||
            name == ApiAssembly.GetName().Name ||
            name.StartsWith("Serilog", StringComparison.Ordinal));
    }

    [Fact]
    public void Infrastructure_ShouldNotDependOn_Api()
    {
        var referencedNames = InfrastructureAssembly.GetReferencedAssemblies()
            .Select(a => a.Name!)
            .ToList();

        referencedNames.Should().NotContain(ApiAssembly.GetName().Name);
    }

    [Fact]
    public void Controllers_ShouldNotDependDirectlyOn_AppDbContext()
    {
        var controllerTypes = ApiAssembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(ControllerBase).IsAssignableFrom(t))
            .ToList();

        controllerTypes.Should().NotBeEmpty();

        foreach (var controller in controllerTypes)
        {
            var ctorParameters = controller.GetConstructors()
                .SelectMany(c => c.GetParameters())
                .Select(p => p.ParameterType);

            ctorParameters.Should().NotContain(typeof(AppDbContext),
                because: $"{controller.Name} must dispatch through MediatR/ISender rather than injecting AppDbContext directly");
            ctorParameters.Should().NotContain(typeof(IAppDbContext),
                because: $"{controller.Name} must dispatch through MediatR/ISender rather than injecting IAppDbContext directly");
        }
    }

    [Fact]
    public void ControllersNamespace_ShouldContainOnlyControllers()
    {
        var nonControllerTypes = ApiAssembly.GetTypes()
            .Where(t => (t.IsPublic || t.IsNestedPublic)
                && t.Namespace is not null
                && (t.Namespace == "TutorHub.Api.Controllers"
                    || t.Namespace.StartsWith("TutorHub.Api.Controllers.", StringComparison.Ordinal))
                && !typeof(ControllerBase).IsAssignableFrom(t))
            .Select(t => t.FullName)
            .ToList();

        nonControllerTypes.Should().BeEmpty(
            because: "HTTP request/response contracts belong in TutorHub.Api.Contracts.<Feature>, never inside Controllers.");
    }

    [Fact]
    public void ApiRequestContracts_ShouldResideInContractsNamespace()
    {
        var requestTypes = ApiAssembly.GetTypes()
            .Where(t => (t.IsPublic || t.IsNestedPublic)
                && t.Name.EndsWith("Request", StringComparison.Ordinal))
            .ToList();

        requestTypes.Should().NotBeEmpty();

        foreach (var requestType in requestTypes)
        {
            requestType.Namespace.Should().StartWith("TutorHub.Api.Contracts.",
                because: $"{requestType.Name} is an HTTP request contract and must live under TutorHub.Api/Contracts/<Feature>.");

            requestType.Name.Should().NotEndWith("ApiRequest",
                because: $"{requestType.Name} already lives under TutorHub.Api.Contracts and should use the standard *Request suffix.");
        }
    }

    [Fact]
    public void ControllerActions_ShouldBindHttpBodiesOnlyToApiContracts()
    {
        var controllerTypes = ApiAssembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(ControllerBase).IsAssignableFrom(t))
            .ToList();

        controllerTypes.Should().NotBeEmpty();

        var violations = new List<string>();

        foreach (var controller in controllerTypes)
        {
            var actions = controller
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any());

            foreach (var action in actions)
            {
                foreach (var param in action.GetParameters())
                {
                    var isExplicitBody = param.GetCustomAttribute<FromBodyAttribute>() is not null;
                    var isOtherBinding =
                        param.GetCustomAttribute<FromRouteAttribute>() is not null ||
                        param.GetCustomAttribute<FromQueryAttribute>() is not null ||
                        param.GetCustomAttribute<FromHeaderAttribute>() is not null ||
                        param.GetCustomAttribute<FromFormAttribute>() is not null ||
                        param.GetCustomAttribute<FromServicesAttribute>() is not null;

                    var paramType = Nullable.GetUnderlyingType(param.ParameterType) ?? param.ParameterType;
                    var isFrameworkOrPrimitive =
                        paramType.IsPrimitive ||
                        paramType.IsEnum ||
                        paramType == typeof(string) ||
                        paramType == typeof(Guid) ||
                        paramType == typeof(decimal) ||
                        paramType == typeof(DateTime) ||
                        paramType == typeof(DateTimeOffset) ||
                        paramType == typeof(DateOnly) ||
                        paramType == typeof(CancellationToken) ||
                        typeof(IFormFile).IsAssignableFrom(paramType) ||
                        typeof(IEnumerable<IFormFile>).IsAssignableFrom(paramType);

                    if (!isExplicitBody && (isOtherBinding || isFrameworkOrPrimitive))
                    {
                        continue;
                    }

                    var isValidContract =
                        paramType.Assembly == ApiAssembly &&
                        paramType.Namespace is not null &&
                        paramType.Namespace.StartsWith("TutorHub.Api.Contracts.", StringComparison.Ordinal) &&
                        paramType.Name.EndsWith("Request", StringComparison.Ordinal);

                    if (!isValidContract)
                    {
                        violations.Add($"{controller.Name}.{action.Name}({param.Name}: {paramType.FullName})");
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            because: "all HTTP JSON request bodies must use dedicated *Request contracts under TutorHub.Api.Contracts.<Feature>, never Application Commands/Queries/Inputs.");
    }
}
