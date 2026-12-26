using System.Reflection;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Docketing.Application;
using IpPlatform.Modules.Docketing.Domain.Aggregates;
using IpPlatform.Modules.Docketing.Infrastructure.Persistence;
using IpPlatform.Modules.OpsAudit.Application.Ports;
using IpPlatform.Modules.OpsAudit.Domain.Aggregates;
using IpPlatform.Modules.OpsAudit.Infrastructure.Persistence;
using IpPlatform.Modules.Payments.Application;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Infrastructure.Persistence;
using IpPlatform.Modules.Tenancy.Application;
using IpPlatform.Modules.Tenancy.Domain.Aggregates;
using IpPlatform.Modules.Tenancy.Infrastructure.Persistence;
using NetArchTest.Rules;
using Xunit;

namespace IpPlatform.ArchitectureTests;

public sealed class DependencyRuleTests
{
    private static readonly Assembly BuildingBlocksDomain = typeof(Money).Assembly;
    private static readonly Assembly BuildingBlocksApplication = typeof(IUnitOfWork).Assembly;
    private static readonly Assembly BuildingBlocksInfrastructure = typeof(OutboxMessage).Assembly;

    private static readonly Assembly TenancyDomain = typeof(Tenant).Assembly;
    private static readonly Assembly TenancyApplication = typeof(TenancyApplicationMarker).Assembly;
    private static readonly Assembly TenancyInfrastructure = typeof(TenancyDbContext).Assembly;

    private static readonly Assembly DocketingDomain = typeof(IpAsset).Assembly;
    private static readonly Assembly DocketingApplication = typeof(DocketingApplicationMarker).Assembly;
    private static readonly Assembly DocketingInfrastructure = typeof(DocketingDbContext).Assembly;

    private static readonly Assembly PaymentsDomain = typeof(RenewalOrder).Assembly;
    private static readonly Assembly PaymentsApplication = typeof(PaymentsApplicationMarker).Assembly;
    private static readonly Assembly PaymentsInfrastructure = typeof(PaymentsDbContext).Assembly;

    private static readonly Assembly OpsAuditDomain = typeof(AuditEntry).Assembly;
    private static readonly Assembly OpsAuditApplication = typeof(IAuditEntryRepository).Assembly;
    private static readonly Assembly OpsAuditInfrastructure = typeof(OpsAuditDbContext).Assembly;

    private static readonly Assembly HostApi = typeof(Program).Assembly;

    [Fact]
    public void BuildingBlocksDomain_HasZeroExternalAssemblyDependencies()
    {
        var disallowed = BuildingBlocksDomain.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name =>
                !name.StartsWith("System", StringComparison.Ordinal) &&
                !string.Equals(name, "netstandard", StringComparison.Ordinal) &&
                !string.Equals(name, "mscorlib", StringComparison.Ordinal))
            .ToList();

        Assert.Empty(disallowed);
    }

    [Theory]
    [MemberData(nameof(DomainAssemblies))]
    public void DomainLayers_HaveNoFrameworkOrOuterLayerDependencies(Assembly domainAssembly)
    {
        var result = Types.InAssembly(domainAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "Microsoft.EntityFrameworkCore",
                "Npgsql",
                "MassTransit",
                "Microsoft.AspNetCore",
                "MediatR",
                "FluentValidation",
                "Azure.Storage.Blobs",
                "Azure.Identity",
                "Renci.SshNet",
                BuildingBlocksApplication.GetName().Name!,
                BuildingBlocksInfrastructure.GetName().Name!,
                TenancyApplication.GetName().Name!,
                TenancyInfrastructure.GetName().Name!,
                DocketingApplication.GetName().Name!,
                DocketingInfrastructure.GetName().Name!,
                PaymentsApplication.GetName().Name!,
                PaymentsInfrastructure.GetName().Name!,
                OpsAuditApplication.GetName().Name!,
                OpsAuditInfrastructure.GetName().Name!,
                HostApi.GetName().Name!)
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(domainAssembly, result));
    }

    [Theory]
    [MemberData(nameof(ApplicationAssemblies))]
    public void ApplicationLayers_HaveNoInfrastructureOrHostDependencies(Assembly appAssembly)
    {
        var result = Types.InAssembly(appAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "Microsoft.EntityFrameworkCore",
                "Npgsql",
                "MassTransit",
                "Microsoft.AspNetCore",
                "Azure.Storage.Blobs",
                "Azure.Identity",
                "Renci.SshNet",
                BuildingBlocksInfrastructure.GetName().Name!,
                TenancyInfrastructure.GetName().Name!,
                DocketingInfrastructure.GetName().Name!,
                PaymentsInfrastructure.GetName().Name!,
                OpsAuditInfrastructure.GetName().Name!,
                HostApi.GetName().Name!)
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(appAssembly, result));
    }

    [Theory]
    [MemberData(nameof(TenancyAssemblies))]
    public void TenancyModule_DoesNotDependOnOtherModules(Assembly tenancyAssembly)
    {
        var result = Types.InAssembly(tenancyAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                DocketingDomain.GetName().Name!,
                DocketingApplication.GetName().Name!,
                DocketingInfrastructure.GetName().Name!,
                PaymentsDomain.GetName().Name!,
                PaymentsApplication.GetName().Name!,
                PaymentsInfrastructure.GetName().Name!,
                OpsAuditDomain.GetName().Name!,
                OpsAuditApplication.GetName().Name!,
                OpsAuditInfrastructure.GetName().Name!)
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(tenancyAssembly, result));
    }

    [Theory]
    [MemberData(nameof(DocketingAssemblies))]
    public void DocketingModule_DoesNotDependOnOtherModules(Assembly docketingAssembly)
    {
        var result = Types.InAssembly(docketingAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                TenancyDomain.GetName().Name!,
                TenancyApplication.GetName().Name!,
                TenancyInfrastructure.GetName().Name!,
                PaymentsDomain.GetName().Name!,
                PaymentsApplication.GetName().Name!,
                PaymentsInfrastructure.GetName().Name!,
                OpsAuditDomain.GetName().Name!,
                OpsAuditApplication.GetName().Name!,
                OpsAuditInfrastructure.GetName().Name!)
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(docketingAssembly, result));
    }

    [Theory]
    [MemberData(nameof(PaymentsAssemblies))]
    public void PaymentsModule_DoesNotDependOnOtherModules(Assembly paymentsAssembly)
    {
        var result = Types.InAssembly(paymentsAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                TenancyDomain.GetName().Name!,
                TenancyApplication.GetName().Name!,
                TenancyInfrastructure.GetName().Name!,
                DocketingDomain.GetName().Name!,
                DocketingApplication.GetName().Name!,
                DocketingInfrastructure.GetName().Name!,
                OpsAuditDomain.GetName().Name!,
                OpsAuditApplication.GetName().Name!,
                OpsAuditInfrastructure.GetName().Name!)
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(paymentsAssembly, result));
    }

    [Theory]
    [MemberData(nameof(OpsAuditAssemblies))]
    public void OpsAuditModule_DoesNotDependOnOtherModules(Assembly opsAuditAssembly)
    {
        var result = Types.InAssembly(opsAuditAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                TenancyDomain.GetName().Name!,
                TenancyApplication.GetName().Name!,
                TenancyInfrastructure.GetName().Name!,
                DocketingDomain.GetName().Name!,
                DocketingApplication.GetName().Name!,
                DocketingInfrastructure.GetName().Name!,
                PaymentsDomain.GetName().Name!,
                PaymentsApplication.GetName().Name!,
                PaymentsInfrastructure.GetName().Name!)
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(opsAuditAssembly, result));
    }

    [Theory]
    [MemberData(nameof(DomainAndApplicationAssemblies))]
    public void DomainAndApplication_DoNotExposeFloatOrDoubleProperties(Assembly assembly)
    {
        var offending = assembly.GetTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(p => p.PropertyType == typeof(float) || p.PropertyType == typeof(double))
                .Select(p => $"{t.FullName}.{p.Name}: {p.PropertyType.Name}"))
            .ToList();

        Assert.Empty(offending);
    }

    [Theory]
    [MemberData(nameof(DomainAndApplicationAssemblies))]
    public void DomainAndApplication_DoNotExposeRawPaymentCardOrAccountProperties(Assembly assembly)
    {
        string[] forbiddenSubstrings = ["CardNumber", "PrimaryAccountNumber", "RawPan", "CardPan", "Cvv", "Cvc", "RawAccountNumber"];

        var offending = assembly.GetTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(p =>
                    string.Equals(p.Name, "Pan", StringComparison.OrdinalIgnoreCase) ||
                    forbiddenSubstrings.Any(tok =>
                        p.Name.Contains(tok, StringComparison.OrdinalIgnoreCase)))
                .Select(p => $"{t.FullName}.{p.Name}"))
            .ToList();

        Assert.Empty(offending);
    }

    [Fact]
    public void PaymentsApplication_DoesNotDependOnHttpClientOrCryptoXml()
    {
        var result = Types.InAssembly(PaymentsApplication)
            .ShouldNot()
            .HaveDependencyOnAny(
                "System.Net.Http",
                "System.Security.Cryptography.Xml",
                "Org.BouncyCastle",
                "Azure.Security.KeyVault")
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(PaymentsApplication, result));
    }

    [Theory]
    [MemberData(nameof(DomainAssemblies))]
    public void DomainLayers_DoNotDependOnPgpOrKeyVaultPackages(Assembly domainAssembly)
    {
        var result = Types.InAssembly(domainAssembly)
            .ShouldNot()
            .HaveDependencyOnAny("Org.BouncyCastle", "Azure.Security.KeyVault")
            .GetResult();

        Assert.True(result.IsSuccessful, FormatFailures(domainAssembly, result));
    }

    public static IEnumerable<object[]> DomainAssemblies =>
    [
        [TenancyDomain],
        [DocketingDomain],
        [PaymentsDomain],
        [OpsAuditDomain]
    ];

    public static IEnumerable<object[]> ApplicationAssemblies =>
    [
        [TenancyApplication],
        [DocketingApplication],
        [PaymentsApplication],
        [OpsAuditApplication]
    ];

    public static IEnumerable<object[]> TenancyAssemblies =>
    [
        [TenancyDomain],
        [TenancyApplication],
        [TenancyInfrastructure]
    ];

    public static IEnumerable<object[]> DocketingAssemblies =>
    [
        [DocketingDomain],
        [DocketingApplication],
        [DocketingInfrastructure]
    ];

    public static IEnumerable<object[]> PaymentsAssemblies =>
    [
        [PaymentsDomain],
        [PaymentsApplication],
        [PaymentsInfrastructure]
    ];

    public static IEnumerable<object[]> OpsAuditAssemblies =>
    [
        [OpsAuditDomain],
        [OpsAuditApplication],
        [OpsAuditInfrastructure]
    ];

    public static IEnumerable<object[]> DomainAndApplicationAssemblies =>
    [
        [BuildingBlocksDomain],
        [TenancyDomain],
        [TenancyApplication],
        [DocketingDomain],
        [DocketingApplication],
        [PaymentsDomain],
        [PaymentsApplication],
        [OpsAuditDomain],
        [OpsAuditApplication]
    ];

    private static string FormatFailures(Assembly assembly, TestResult result) =>
        $"{assembly.GetName().Name} violated dependency rules: {string.Join(", ", result.FailingTypeNames ?? [])}";
}
