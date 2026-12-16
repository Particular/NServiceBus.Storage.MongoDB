namespace NServiceBus.Storage.MongoDB.Tests;

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Particular.Approvals;

// MongoDB.Driver is not annotated as trim or AOT compatible, so this package cannot set IsAotCompatible.
// This test builds the package with VerifyReferenceAotCompatibility and VerifyReferenceTrimCompatibility
// and approves the resulting warnings. The approved warnings are expected today. When the test fails
// because warnings disappeared or changed, revisit marking the package as AOT compatible
// Once the approved file is empty, delete this test and set IsAotCompatible in NServiceBus.Storage.MongoDB.csproj.
//
// See https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/libraries for more details.
[TestFixture]
public partial class AotCompatibilityWarnings
{
    [Test]
    [CancelAfter(120_000)]
    public async Task ApproveAotCompatibilityWarnings(CancellationToken cancellationToken = default)
    {
        var projectPath = Path.GetFullPath(Path.Combine(
            TestContext.CurrentContext.TestDirectory,
            "..", "..", "..", "..",
            "NServiceBus.Storage.MongoDB",
            "NServiceBus.Storage.MongoDB.csproj"));

        var warnings = await BuildWithReferenceVerification(projectPath, cancellationToken);

        Approver.Verify(warnings);
    }

    static async Task<string> BuildWithReferenceVerification(string projectPath, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        startInfo.ArgumentList.Add("build");
        startInfo.ArgumentList.Add(projectPath);
        startInfo.ArgumentList.Add("-c:Release");
        // The reference checks are analyzer diagnostics, which only appear when the compiler runs.
        startInfo.ArgumentList.Add("--no-incremental");
        startInfo.ArgumentList.Add("-p:IsAotCompatible=true");
        startInfo.ArgumentList.Add("-p:VerifyReferenceAotCompatibility=true");
        startInfo.ArgumentList.Add("-p:VerifyReferenceTrimCompatibility=true");
        startInfo.ArgumentList.Add("-p:TreatWarningsAsErrors=false");
        startInfo.ArgumentList.Add("-p:IsPackable=false");

        using var process = Process.Start(startInfo)!;

        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken);

        var output = await outputTask;
        var error = await errorTask;

        Assert.That(process.ExitCode, Is.Zero, $"Build failed:{Environment.NewLine}{error}{Environment.NewLine}{output}");

        var warnings = ILWarningRegex().Matches(output)
            .Select(m => ScrubLine(m.Value.Trim()))
            .Distinct()
            .OrderBy(w => w, StringComparer.Ordinal)
            .ToList();

        var result = new StringBuilder()
            .AppendLine("The following AOT and trimming warnings are present in NServiceBus.Storage.MongoDB.")
            .AppendLine("A change to this list means a dependency, most likely MongoDB.Driver, changed its AOT compatibility.")
            .AppendLine("-----");

        foreach (var group in warnings.GroupBy(w => FileRegex().Match(w).Groups["file"].Value).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            _ = result.AppendLine().AppendLine(group.Key);
            foreach (var warning in group)
            {
                _ = result.AppendLine($"  {MessageRegex().Match(warning).Groups["msg"].Value}");
            }
        }

        return result.ToString();
    }

    static string ScrubLine(string line)
    {
        line = ProjectPathSuffixRegex().Replace(line, "");
        line = PathPrefixRegex().Replace(line, "", 1);
        line = line.Replace('\\', '/');
        line = LineNumbersRegex().Replace(line, "");
        return line;
    }

    [GeneratedRegex(@"^.+?(?=src[\\/].*: warning )", RegexOptions.IgnoreCase)]
    private static partial Regex PathPrefixRegex();

    [GeneratedRegex(@"\(\d+,\d+\)")]
    private static partial Regex LineNumbersRegex();

    [GeneratedRegex(@"\s*\[[^\]]+[/\\][^\]]+\]$")]
    private static partial Regex ProjectPathSuffixRegex();

    [GeneratedRegex(@".+: warning IL[23]\d{3}.+")]
    private static partial Regex ILWarningRegex();

    [GeneratedRegex(@"^(?<file>[^\s:]+)")]
    private static partial Regex FileRegex();

    [GeneratedRegex(@": warning (?<msg>IL[23]\d{3}:.+)$")]
    private static partial Regex MessageRegex();
}
