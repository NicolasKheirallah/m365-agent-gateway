using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using M365Gateway.Infrastructure.Policy;

namespace M365Gateway.Tests.TestSupport;

public sealed class OpaTestServer : IAsyncDisposable
{
    private readonly Process _process;
    public string BaseUrl { get; }
    public string BinaryPath { get; }

    private OpaTestServer(Process process, string baseUrl, string binaryPath)
    {
        _process = process;
        BaseUrl = baseUrl;
        BinaryPath = binaryPath;
    }

    public static async Task<OpaTestServer> StartAsync()
    {
        var root = FindRepositoryRoot();
        var binary = Environment.GetEnvironmentVariable("OPA_BINARY") ?? Path.Combine(root, ".tools", "opa");
        if (!File.Exists(binary) && !OperatingSystem.IsWindows()) binary += ".exe";
        if (!File.Exists(binary))
        {
            binary = Environment.GetEnvironmentVariable("OPA_BINARY") ?? Path.Combine(root, ".tools", "opa");
        }
        if (!File.Exists(binary))
        {
            throw new InvalidOperationException(
                $"OPA binary not found at '{binary}'. Run scripts/bootstrap-tools.sh or set OPA_BINARY. Policy parity tests fail rather than silently skipping.");
        }

        var port = GetFreeLoopbackPort();
        var baseUrl = $"http://127.0.0.1:{port}";
        var policyPath = Path.Combine(root, "policies", "rego", "gateway.rego");
        var startInfo = new ProcessStartInfo(binary)
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("run");
        startInfo.ArgumentList.Add("--server");
        startInfo.ArgumentList.Add("--addr");
        startInfo.ArgumentList.Add($"127.0.0.1:{port}");
        startInfo.ArgumentList.Add("--log-level");
        startInfo.ArgumentList.Add("error");
        startInfo.ArgumentList.Add(policyPath);
        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start OPA process.");
        var server = new OpaTestServer(process, baseUrl, binary);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(2) };
            var payload = new { input = PolicyEvaluationInput.Build(PolicyTestData.BaseContext()) };
            for (var i = 0; i < 60; i++)
            {
                if (process.HasExited)
                {
                    var stderr = await process.StandardError.ReadToEndAsync();
                    throw new InvalidOperationException($"OPA exited during startup with code {process.ExitCode}: {stderr}");
                }
                try
                {
                    using var response = await http.PostAsJsonAsync("/v1/data/m365/gateway/decision", payload);
                    if (response.IsSuccessStatusCode)
                    {
                        await using var stream = await response.Content.ReadAsStreamAsync();
                        using var doc = await JsonDocument.ParseAsync(stream);
                        if (doc.RootElement.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object)
                        {
                            return server;
                        }
                    }
                }
                catch (HttpRequestException)
                {
                }
                await Task.Delay(100);
            }
            throw new InvalidOperationException("OPA did not become ready with the gateway policy within the startup budget.");
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "policies", "rego", "gateway.rego")) &&
                File.Exists(Path.Combine(dir.FullName, "M365AgentGateway.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root from test output directory.");
    }

    private static int GetFreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
        {
        }
        _process.Dispose();
    }
}
