using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

namespace Codelaxy.Tests.Invariants;

// P1.2 gate "No consumer parses Git output outside Codelaxy.Git" and scope "One truth: no consumer
// derives repository state independently". Every project in src/ is classified; the compiled consumer
// assemblies are read as metadata only (type and member references, string literals, P/Invoke
// definitions); nothing is loaded or executed. Each consumer assembly is read from the build output of
// its own project (src/<project>/bin/<host>/<configuration>/<tfm>); Codelaxy.Tests.csproj references
// Codelaxy.Cli with ReferenceOutputAssembly="false", which only orders the build (Cli is built before
// this test project, so a stale Cli assembly is never read) and changes no lock file.
//
// A consumer may use from Codelaxy.Git only the snapshot entry point listed in AllowedGitMembers
// (a closed list: any other type or member, including a public type added later, is a violation). It may
// not start processes, reach code by reflection through the listed APIs, call native code, or name a
// .git directory in a string literal. The assemblies a consumer may reference are a closed list as well
// (Codelaxy.Contracts, Codelaxy.Core, Codelaxy.Git and System.*), so a library that reads repositories on
// its own (for example a third-party Git library) is a violation.
//
// What this test does NOT guarantee (stated plainly):
// - No consumer exists yet (Codelaxy.Cli prints "Hello, World!", Codelaxy.Core has no sources). The
//   test guards future code; today "one truth" holds only because there is no code that could break it.
// - It sees references, not meaning: a consumer can still derive from a Snapshot something the Snapshot
//   does not say, read files of a repository through a path built at run time without a ".git" literal,
//   or parse Git output that it obtained another way (for example from a file).
// - Reflection is blocked only through the listed APIs; dynamic, expression trees or other indirect
//   ways are not enumerated.
// - Only the assemblies of the classified projects are read.
// - The lists of allowed members and referenced assemblies grow only by a deliberate change of this test;
//   an assembly whose name starts with "System." is trusted as it is.
public sealed class ConsumerBoundaryInvariantTests
{
    private const string GitAssembly = "Codelaxy.Git";

    // Every project in src/: true = consumer, false = the Git boundary itself.
    private static readonly Dictionary<string, bool> SourceProjects = new(StringComparer.Ordinal)
    {
        ["Codelaxy.Cli"] = true,
        ["Codelaxy.Core"] = true,
        ["Codelaxy.Contracts"] = true,
        [GitAssembly] = false,
    };

    // Closed allow-list per member; ".ctor/N" = constructor with N parameters.
    private static readonly Dictionary<string, string[]> AllowedGitMembers = new(
        StringComparer.Ordinal
    )
    {
        ["Codelaxy.Git.GitSnapshotBuilder"] = [".ctor/1", "BuildAsync"],
        ["Codelaxy.Git.GitSnapshotBuildResult"] =
        [
            "get_Snapshot",
            "get_Diagnostic",
            "get_Succeeded",
        ],
        ["Codelaxy.Git.GitProcessRunner"] = [".ctor/0"],
    };

    // Closed list of assemblies a consumer may reference, besides those whose name starts with "System.".
    // Today the three consumers reference only System.* assemblies (System.Runtime, System.Console,
    // System.Collections, System.Memory, System.Text.Json).
    private static readonly string[] AllowedReferencedAssemblies =
    [
        "Codelaxy.Contracts",
        "Codelaxy.Core",
        GitAssembly,
    ];

    private static readonly string[] ForbiddenTypes =
    [
        "System.Diagnostics.Process",
        "System.Diagnostics.ProcessStartInfo",
        "System.Activator",
        "System.Reflection.Emit.ILGenerator",
    ];

    private static readonly (string Type, string Member)[] ForbiddenMembers =
    [
        ("System.Type", "GetType"),
        ("System.Type", "InvokeMember"),
        ("System.Reflection.Assembly", "Load"),
        ("System.Reflection.Assembly", "LoadFrom"),
        ("System.Reflection.Assembly", "LoadFile"),
        ("System.Reflection.Assembly", "GetType"),
        ("System.Reflection.MethodBase", "Invoke"),
    ];

    private static readonly Regex GitDirectoryLiteral = new(
        @"(?:^|[\\/])\.git(?:$|[\\/])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    [Fact]
    public void EveryProjectInSrc_IsClassifiedForTheConsumerBoundary()
    {
        var projects = Directory
            .EnumerateFiles(
                Path.Combine(FindRepositoryRoot(), "src"),
                "*.csproj",
                SearchOption.AllDirectories
            )
            .Select(Path.GetFileNameWithoutExtension)
            .Order(StringComparer.Ordinal)
            .ToList();

        var unclassified = projects.Where(p => !SourceProjects.ContainsKey(p!)).ToList();

        Assert.True(
            unclassified.Count == 0,
            "projects in src/ without a classification for the consumer boundary: "
                + string.Join(", ", unclassified)
        );
    }

    [Fact]
    public void Consumers_UseOnlyTheSnapshotEntryPointOfCodelaxyGit()
    {
        var violations = new List<string>();

        foreach (var consumer in SourceProjects.Where(p => p.Value).Select(p => p.Key))
        {
            var path = ConsumerAssemblyPath(consumer);
            Assert.True(File.Exists(path), $"consumer assembly not found: {path}");
            violations.AddRange(Inspect(consumer, path));
        }

        Assert.True(
            violations.Count == 0,
            "boundary violations:\n" + string.Join("\n", violations)
        );
    }

    private static List<string> Inspect(string consumer, string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();

        return
        [
            .. InspectAssemblyReferences(consumer, metadata),
            .. InspectTypeReferences(consumer, metadata),
            .. InspectMemberReferences(consumer, metadata),
            .. InspectStringLiterals(consumer, metadata),
            .. InspectNativeCalls(consumer, metadata),
        ];
    }

    private static IEnumerable<string> InspectAssemblyReferences(
        string consumer,
        MetadataReader metadata
    )
    {
        foreach (var handle in metadata.AssemblyReferences)
        {
            var name = metadata.GetString(metadata.GetAssemblyReference(handle).Name);

            if (
                !name.StartsWith("System.", StringComparison.Ordinal)
                && !AllowedReferencedAssemblies.Contains(name, StringComparer.Ordinal)
            )
            {
                yield return $"{consumer}: referenced assembly {name} is not on the allow-list";
            }
        }
    }

    private static IEnumerable<string> InspectTypeReferences(
        string consumer,
        MetadataReader metadata
    )
    {
        foreach (var handle in metadata.TypeReferences)
        {
            var (assembly, fullName) = Describe(metadata, handle);

            if (assembly == GitAssembly && !AllowedGitMembers.ContainsKey(fullName))
            {
                yield return $"{consumer}: type {fullName} of Codelaxy.Git is not on the allow-list";
            }

            if (ForbiddenTypes.Contains(fullName, StringComparer.Ordinal))
            {
                yield return $"{consumer}: forbidden type {fullName}";
            }
        }
    }

    private static IEnumerable<string> InspectMemberReferences(
        string consumer,
        MetadataReader metadata
    )
    {
        foreach (var handle in metadata.MemberReferences)
        {
            var member = metadata.GetMemberReference(handle);

            if (member.Parent.Kind != HandleKind.TypeReference)
            {
                continue;
            }

            var (assembly, fullName) = Describe(metadata, (TypeReferenceHandle)member.Parent);
            var name = metadata.GetString(member.Name);
            var key =
                name == ".ctor"
                    ? ".ctor/"
                        + ParameterCount(metadata, member.Signature)
                            .ToString(CultureInfo.InvariantCulture)
                    : name;

            if (
                assembly == GitAssembly
                && AllowedGitMembers.TryGetValue(fullName, out var allowed)
                && !allowed.Contains(key, StringComparer.Ordinal)
            )
            {
                yield return $"{consumer}: member {fullName}::{key} is not on the allow-list";
            }

            if (ForbiddenMembers.Contains((fullName, name)))
            {
                yield return $"{consumer}: forbidden member {fullName}::{name}";
            }
        }
    }

    private static IEnumerable<string> InspectStringLiterals(
        string consumer,
        MetadataReader metadata
    )
    {
        var handle = MetadataTokens.UserStringHandle(1);

        while (!handle.IsNil)
        {
            var text = metadata.GetUserString(handle);

            if (GitDirectoryLiteral.IsMatch(text))
            {
                yield return $"{consumer}: string literal naming a .git directory: \"{text}\"";
            }

            handle = metadata.GetNextHandle(handle);
        }
    }

    private static IEnumerable<string> InspectNativeCalls(string consumer, MetadataReader metadata)
    {
        foreach (var handle in metadata.MethodDefinitions)
        {
            var method = metadata.GetMethodDefinition(handle);

            if (method.Attributes.HasFlag(MethodAttributes.PinvokeImpl))
            {
                yield return $"{consumer}: P/Invoke method {metadata.GetString(method.Name)}";
            }
        }
    }

    private static (string Assembly, string FullName) Describe(
        MetadataReader metadata,
        TypeReferenceHandle handle
    )
    {
        var type = metadata.GetTypeReference(handle);
        var name = metadata.GetString(type.Name);

        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
        {
            var (assembly, outer) = Describe(metadata, (TypeReferenceHandle)type.ResolutionScope);
            return (assembly, outer + "+" + name);
        }

        var assemblyName =
            type.ResolutionScope.Kind == HandleKind.AssemblyReference
                ? metadata.GetString(
                    metadata
                        .GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope)
                        .Name
                )
                : "";
        var ns = metadata.GetString(type.Namespace);

        return (assemblyName, ns.Length == 0 ? name : ns + "." + name);
    }

    private static int ParameterCount(MetadataReader metadata, BlobHandle signature)
    {
        var blob = metadata.GetBlobReader(signature);
        var header = blob.ReadSignatureHeader();

        if (header.IsGeneric)
        {
            blob.ReadCompressedInteger();
        }

        return blob.ReadCompressedInteger();
    }

    // Same layout rule as the test proxies: <project>/bin/<host>/<configuration>/<tfm>.
    private static string ConsumerAssemblyPath(string project)
    {
        var tfm = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = tfm.Parent!;
        var host = configuration.Parent!;

        return Path.Combine(
            FindRepositoryRoot(),
            "src",
            project,
            "bin",
            host.Name,
            configuration.Name,
            tfm.Name,
            project + ".dll"
        );
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Codelaxy.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the Codelaxy repository root.");
    }
}
