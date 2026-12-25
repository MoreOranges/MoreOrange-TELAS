using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TELAS.Core.Dependencies;
using TELAS.Core.SystemCheck;

Console.OutputEncoding = Encoding.UTF8;

var jsonOptions = new JsonSerializerOptions
{
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
};

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        name = "telas-cli",
        version = "0.1.0",
        commands = new[]
        {
            "check-system [--path <dir>] [--include-models]",
            "check-deps"
        }
    }, jsonOptions));
    return 0;
}

switch (args[0].ToLowerInvariant())
{
    case "check-system":
    {
        string targetPath = AppContext.BaseDirectory;
        bool includeModels = false;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--path" && i + 1 < args.Length)
            {
                targetPath = args[++i];
            }
            else if (args[i] == "--include-models")
            {
                includeModels = true;
            }
        }

        var probe = new WindowsHardwareProbe();
        var snapshot = probe.Capture(targetPath);
        var result = SystemEvaluator.Evaluate(snapshot, new SystemCheckOptions(targetPath, includeModels));
        Console.WriteLine(JsonSerializer.Serialize(result, jsonOptions));
        return result.CanProceed ? 0 : 2;
    }

    case "check-deps":
    {
        var result = DependencyChecker.CheckAll();
        Console.WriteLine(JsonSerializer.Serialize(result, jsonOptions));
        return result.HasBlockingIssues ? 2 : 0;
    }

    default:
        Console.Error.WriteLine(JsonSerializer.Serialize(new
        {
            error = $"Unknown command: {args[0]}"
        }, jsonOptions));
        return 1;
}
