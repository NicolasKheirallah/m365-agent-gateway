using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace M365Gateway.Tests.TestSupport;

/// <summary>Minimal host environment for unit-testing configuration rules that depend on the environment name.</summary>
public sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = environmentName;
    public string ApplicationName { get; set; } = "M365Gateway.Server";
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
