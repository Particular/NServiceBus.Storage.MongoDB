#nullable enable

namespace NServiceBus.Storage.MongoDB.Tests;

using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using NUnit.Framework;

static partial class PublishWarnings
{
    public static string[] FindWarnings(string output) => Find(output, WarningCode());

    public static string[] FindCoreWarnings(string output, params string[] warningCodes) =>
        [.. Lines(output).Where(IsCoreWarning).Where(line => warningCodes.Contains(WarningCode().Match(line).Groups["code"].Value, StringComparer.OrdinalIgnoreCase)).Distinct()];

    public static void AssertNoComponentWarnings(string output) =>
        Assert.That(FindComponentWarnings(output), Is.Empty, "NServiceBus.Storage.MongoDB emitted trim or Native AOT warnings.");

    public static string[] FindDriverWarnings(string output) => Find(output, DriverWarning());

    public static string[] FindConsumerWarnings(string output, string projectDirectory, params string[] warningCodes)
    {
        var comparison = projectDirectory.Contains('\\')
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var directory = NormalizePath(projectDirectory).TrimEnd('/') + "/";
        return [.. Lines(output).Where(line =>
        {
            var file = WarningFilePath().Match(line);
            var warning = WarningCode().Match(line);
            return file.Success && warning.Success && warningCodes.Contains(warning.Groups["code"].Value, StringComparer.OrdinalIgnoreCase)
                && NormalizePath(file.Groups["path"].Value).StartsWith(directory, comparison);
        }).Distinct()];
    }

    public static string[] FindComponentWarnings(string output) => [.. Lines(output).Where(IsComponentWarning).Distinct()];

    // The component also declares types in the NServiceBus namespace, so a component warning never counts as a Core warning.
    static bool IsCoreWarning(string line) =>
        !IsComponentWarning(line)
        && (CoreLocationWarning().IsMatch(line) || (!WarningFilePath().IsMatch(line) && WarningMemberStartsWithType(line, CoreTypeNames)));

    // The test project does not reference NServiceBus.Storage.MongoDB.TransactionalSession, whose types all start with Mongo.
    static bool IsComponentWarning(string line) =>
        ComponentLocationWarning().IsMatch(line)
        || WarningMemberStartsWith(line, text => ComponentTypeNames.Any(typeName => StartsWithType(text, typeName))
            || text.StartsWith("NServiceBus.TransactionalSession.Mongo", StringComparison.Ordinal));

    static bool WarningMemberStartsWithType(string line, string[] typeNames) =>
        WarningMemberStartsWith(line, text => typeNames.Any(typeName => StartsWithType(text, typeName)));

    // ILLink and ILC can report a member without a source location, either before or after the warning code.
    static bool WarningMemberStartsWith(string line, Func<string, bool> startsWith)
    {
        var member = WarningMember().Match(line);
        return member.Success && (startsWith(member.Groups["origin"].Value) || startsWith(member.Groups["member"].Value));
    }

    static bool StartsWithType(string text, string typeName) =>
        text.StartsWith(typeName, StringComparison.Ordinal)
        && (text.Length == typeName.Length || !(char.IsLetterOrDigit(text[typeName.Length]) || text[typeName.Length] == '_'));

    static string[] TopLevelTypeNames(Assembly assembly) => [.. assembly.GetTypes()
        .Where(type => !type.IsNested && !type.IsDefined(typeof(CompilerGeneratedAttribute), false))
        .Select(type => type.FullName!.Split('`')[0])];

    // Core compiles the FastExpressionCompiler and Particular.Licensing sources into its own assembly.
    static readonly string[] CoreTypeNames = TopLevelTypeNames(typeof(IMessageSession).Assembly);

    static readonly string[] ComponentTypeNames = TopLevelTypeNames(typeof(MongoPersistence).Assembly);

    static string[] Find(string output, Regex warning) => [.. Lines(output).Where(line => warning.IsMatch(line)).Distinct()];

    static string[] Lines(string output) => output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    // On macOS the compiler can resolve the /var symlink in a temporary project path.
    static string NormalizePath(string path) =>
        path.StartsWith("/private/var/", StringComparison.Ordinal) ? path["/private".Length..] : path.Replace('\\', '/');

    [GeneratedRegex(@"warning (?<code>IL\d{4}):", RegexOptions.IgnoreCase)]
    private static partial Regex WarningCode();

    [GeneratedRegex(@"^\s*(?<path>.+?)\(\d+(,\d+)*\): ")]
    private static partial Regex WarningFilePath();

    [GeneratedRegex("""
        (?:
            (?:\bNServiceBus\.Core(?:[/\\]|\.dll\b)|fastexpressioncompiler\.internal\.src|particular\.licensing\.sources)
            .*? warning\s IL[23]\d{3}:
          | warning\s IL[23]\d{3}: \s* Assembly\s 'NServiceBus\.Core'
        )
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex CoreLocationWarning();

    [GeneratedRegex(@"^\s*(?:(?<origin>.*?)\s*:\s*)?(?:(?:Trim|AOT)\s+analysis\s+)?warning\s+IL[23]\d{3}:\s*(?:(?:Method|Field|Type)\s+'?)?(?<member>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex WarningMember();

    // Matches the component's source folders, not the repository name, which also appears in checkout paths.
    [GeneratedRegex("""
        (?:
            (?:[/\\]src[/\\]NServiceBus\.Storage\.MongoDB(?:\.TransactionalSession)?[/\\]|\bNServiceBus\.Storage\.MongoDB(?:\.TransactionalSession)?\.dll\b)
            .*? warning\s IL[23]\d{3}:
          | warning\s IL[23]\d{3}: \s* Assembly\s 'NServiceBus\.Storage\.MongoDB
        )
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex ComponentLocationWarning();

    [GeneratedRegex("""
        (?:
            (?:[/\\]MongoDB\.(?:Bson|Driver)[/\\]|(?<![\w.])MongoDB\.(?:Bson|Driver)\.dll\b)
            .*? warning\s IL[23]\d{3}:
          | warning\s IL[23]\d{3}: \s* (?:(?:Method|Field|Type)\s+'?)?
            (?:MongoDB\.(?:Bson|Driver)\.|Assembly\s 'MongoDB\.(?:Bson|Driver)')
        )
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex DriverWarning();
}
