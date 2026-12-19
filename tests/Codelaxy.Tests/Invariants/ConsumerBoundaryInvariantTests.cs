using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

namespace Codelaxy.Tests.Invariants;

// P1.2 gate "No consumer parses Git output outside Codelaxy.Git" and scope "One truth: no consumer
// derives repository state independently". Every project in src/ (any *.*proj) is classified; the
// compiled consumer assemblies are read as metadata only (type and member references, string literals,
// P/Invoke definitions); nothing is loaded or executed. Each consumer assembly is read from the build
// output of its own project (src/<project>/bin/<host>/<configuration>/<tfm>); Codelaxy.Tests.csproj
// references Codelaxy.Cli with ReferenceOutputAssembly="false", so Cli is built before this test project
// (a stale Cli assembly is never read) and no lock file changes. Codelaxy.Cli.dll is not copied to the
// test output; the Cli apphost, deps.json and runtimeconfig.json are, as for the test proxies.
//
// A consumer may use from Codelaxy.Git only the snapshot entry point listed in AllowedGitMembers
// (a closed list by full signature including the return type: any other type or member, including a
// public type, an overload added later or a member whose return type changed, is a violation).
// It may not start processes, reach code by reflection through the listed APIs (of Activator only
// the parameterless CreateInstance<T>() that `new T()` compiles to is allowed),
// call native code through P/Invoke, NativeLibrary or Marshal.GetDelegateForFunctionPointer, or name a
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
// - Only string literals of the user string heap are read; UTF-8 literals ("..."u8) are not.
// - Reflection is blocked only through the listed APIs; dynamic, expression trees or other indirect
//   ways are not enumerated.
// - Native code is blocked only through the listed ways; function pointers (delegate* unmanaged, calli)
//   are not detected.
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

    // Closed allow-list per member, by full signature: name, ``N for N generic parameters, the parameter
    // types and the return type (see SignatureKey).
    private static readonly Dictionary<string, string[]> AllowedGitMembers = new(
        StringComparer.Ordinal
    )
    {
        ["Codelaxy.Git.GitSnapshotBuilder"] =
        [
            ".ctor(Codelaxy.Git.GitProcessRunner):System.Void",
            "BuildAsync(System.String,System.Threading.CancellationToken):System.Threading.Tasks.Task`1<Codelaxy.Git.GitSnapshotBuildResult>",
        ],
        ["Codelaxy.Git.GitSnapshotBuildResult"] =
        [
            "get_Snapshot():Codelaxy.Contracts.Snapshot",
            "get_Diagnostic():System.String",
            "get_Succeeded():System.Boolean",
        ],
        ["Codelaxy.Git.GitProcessRunner"] = [".ctor():System.Void"],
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
        "System.Reflection.Emit.ILGenerator",
        "System.Runtime.InteropServices.NativeLibrary",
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
        ("System.Runtime.InteropServices.Marshal", "GetDelegateForFunctionPointer"),
    ];

    // Every member of these types is forbidden except the listed signatures. `new T()` with the new()
    // constraint compiles to Activator.CreateInstance<T>(), which creates only a type the code names.
    private static readonly Dictionary<string, string[]> ForbiddenTypesExcept = new(
        StringComparer.Ordinal
    )
    {
        ["System.Activator"] = ["CreateInstance``1():!!0"],
    };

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
                "*.*proj",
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
            var key = SignatureKey(metadata, name, member.Signature);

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

            if (
                ForbiddenTypesExcept.TryGetValue(fullName, out var except)
                && !except.Contains(key, StringComparer.Ordinal)
            )
            {
                yield return $"{consumer}: forbidden member {fullName}::{key}";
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

    // Name``N(T1,T2,...):R for a method with N generic parameters (``N left out for 0) and return type R;
    // a field is its name. Types are full names (nested types with +, generic arguments in <>), so an
    // overload, a constructor added later or a changed return type under an allowed name has another key.
    private static string SignatureKey(MetadataReader metadata, string name, BlobHandle signature)
    {
        if (metadata.GetBlobReader(signature).ReadSignatureHeader().Kind != SignatureKind.Method)
        {
            return name;
        }

        var method = metadata.GetBlobReader(signature);
        var decoded = new SignatureDecoder<string, object?>(
            SignatureTypeNames.Instance,
            metadata,
            genericContext: null
        ).DecodeMethodSignature(ref method);
        var generic =
            decoded.GenericParameterCount == 0
                ? ""
                : "``" + decoded.GenericParameterCount.ToString(CultureInfo.InvariantCulture);

        return name
            + generic
            + "("
            + string.Join(",", decoded.ParameterTypes)
            + "):"
            + decoded.ReturnType;
    }

    private sealed class SignatureTypeNames : ISignatureTypeProvider<string, object?>
    {
        public static readonly SignatureTypeNames Instance = new();

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => "System." + typeCode;

        public string GetTypeFromDefinition(
            MetadataReader reader,
            TypeDefinitionHandle handle,
            byte rawTypeKind
        )
        {
            var type = reader.GetTypeDefinition(handle);
            var name = reader.GetString(type.Name);
            var ns = reader.GetString(type.Namespace);

            return ns.Length == 0 ? name : ns + "." + name;
        }

        public string GetTypeFromReference(
            MetadataReader reader,
            TypeReferenceHandle handle,
            byte rawTypeKind
        ) => Describe(reader, handle).FullName;

        public string GetTypeFromSpecification(
            MetadataReader reader,
            object? genericContext,
            TypeSpecificationHandle handle,
            byte rawTypeKind
        ) => reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetArrayType(string elementType, ArrayShape shape) =>
            elementType + "[" + new string(',', shape.Rank - 1) + "]";

        public string GetByReferenceType(string elementType) => elementType + "&";

        public string GetPointerType(string elementType) => elementType + "*";

        public string GetPinnedType(string elementType) => elementType;

        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) =>
            unmodifiedType;

        public string GetGenericInstantiation(
            string genericType,
            ImmutableArray<string> typeArguments
        ) => genericType + "<" + string.Join(",", typeArguments) + ">";

        public string GetGenericTypeParameter(object? genericContext, int index) =>
            "!" + index.ToString(CultureInfo.InvariantCulture);

        public string GetGenericMethodParameter(object? genericContext, int index) =>
            "!!" + index.ToString(CultureInfo.InvariantCulture);

        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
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
