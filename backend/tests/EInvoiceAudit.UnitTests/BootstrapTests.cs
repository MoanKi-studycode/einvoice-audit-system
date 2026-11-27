using FluentAssertions;

namespace EInvoiceAudit.UnitTests;

public class BootstrapTests
{
    [Fact]
    public void Domain_Assembly_Should_Have_No_Project_Or_ThirdParty_Dependencies()
    {
        var domainAssembly = typeof(EInvoiceAudit.Domain.AssemblyMarker).Assembly;
        var referencedNames = domainAssembly
            .GetReferencedAssemblies()
            .Select(a => a.Name)
            .ToList();

        referencedNames.Should().OnlyContain(name =>
            name != null && (name.StartsWith("System.") || name == "netstandard" || name == "mscorlib"));
    }
}
