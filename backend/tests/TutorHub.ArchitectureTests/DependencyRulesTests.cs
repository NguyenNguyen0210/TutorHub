using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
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

        foreach (var controller in controllerTypes.Where(c => c.Name != "DevPaymentSimulatorController"))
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
}
