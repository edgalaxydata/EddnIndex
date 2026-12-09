using System.Diagnostics;
using System.IO.Abstractions;
using EddnIndex.Common;
using EddnIndex.Common.Models;
using EddnIndexUpdate;
using EddnIndexUpdate.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var cmdlineargs = new Dictionary<string, string?>();
var dirnames = new List<string>();

var mapopts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["exit-on-bad-data"] = "FileProcessor:ExitOnBadData",
    ["break-on-bad-data"] = "FileProcessor:BreakOnBadData",
    ["basedir"] = "FileProcessor:BaseDir",
    ["reprocess"] = "FileProcessor:Reprocess",
    ["wait"] = "WaitForDebugger",
};

for (int i = 0; i < args.Length; i++)
{
    if (args[i].StartsWith("--"))
    {
        string key, value;

        switch (args[i], args[i].Split('=', 2), args.Length > i + 1 && !args[i + 1].StartsWith("--") ? args[i + 1] : null)
        {
            case (_, [string opt, string optarg], _):
                key = opt[2..];
                value = optarg;
                break;
            case (string opt, _, string optarg):
                key = opt[2..];
                value = optarg;
                i++;
                break;
            case (string opt, _, _) when opt.StartsWith("--no-", StringComparison.OrdinalIgnoreCase):
                key = opt[5..];
                value = "false";
                break;
            default:
                key = args[i];
                value = "true";
                break;
        }

        if (mapopts.TryGetValue(key, out string? mapkey))
        {
            key = mapkey;
        }

        cmdlineargs[key] = value;
    }
    else
    {
        dirnames.Add(args[i]);
    }
}

var builderSettings = new HostApplicationBuilderSettings
{
    ContentRootPath = AppContext.BaseDirectory
};

var builder = Host.CreateApplicationBuilder(builderSettings);

if (OperatingSystem.IsLinux())
{
    builder.Configuration.AddKeyPerFile("/run/secrets", optional: true, reloadOnChange: true);
}

builder.Configuration.AddInMemoryCollection(cmdlineargs);

builder.Services.AddHttpClient();
builder.Services.AddSingleton<IFileSystem, Testably.Abstractions.RealFileSystem>();

builder.Services.AddDbContextFactory<EDDNContext>(opts => opts.ConfigureDB(builder.Configuration.GetSection("Database")));

builder.Services.AddOptions<FileProcessorSettings>()
                .BindConfiguration("FileProcessor")
                .ValidateDataAnnotations()
                .ValidateOnStart();

builder.Services.AddSingleton<FileProcessor>();

using var host = builder.Build();
var svcprov = host.Services;

await host.StartAsync();

var lifetime = svcprov.GetRequiredService<IHostApplicationLifetime>();

try
{
    var processor = svcprov.GetRequiredService<FileProcessor>();
    var canceltoken = lifetime.ApplicationStopping;

    if (builder.Configuration.GetValue<bool?>("WaitForDebugger") == true)
    {
        while (!Debugger.IsAttached)
        {
            Thread.Sleep(500);
        }

        Debugger.Break();
    }

    await processor.ProcessDirectoriesAsync(dirnames, canceltoken);
}
catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
{
    // ignore cancellation
}
finally
{
    await host.StopAsync();
}
