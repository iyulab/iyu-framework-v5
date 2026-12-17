#!/usr/bin/env bash
#
# Does each package work on the dependencies it declares?
#
# The packages build against each other's source, but a consumer gets the published versions their
# nuspecs name. Packages on different version lines are released apart, so a package can be built on
# changes to another line that nobody can restore yet: it restores and compiles, and fails in the
# consumer's process with FileNotFoundException or MissingMethodException.
#
# This restores the packages of a directory the way a consumer does -- they come from the directory,
# everything else from nuget.org at the versions they declare -- and has the runtime load every
# assembly theirs were built against, load every type they define, and find every type and member they
# refer to (not the members of generic types).
#
# Usage:
#   package-closure.sh <directory with .nupkg files>
#   package-closure.sh <directory> <id> <version> ...   # check these, wherever they are published
#
# Needs the .NET SDK and access to nuget.org.

set -euo pipefail

[ $# -ge 1 ] && [ -d "$1" ] || { echo "usage: $0 <directory> [<id> <version> ...]" >&2; exit 2; }
ARTIFACTS="$(cd "$1" && { pwd -W 2>/dev/null || pwd; })"; shift

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

if [ $# -eq 0 ]; then
  for file in "$ARTIFACTS"/*.nupkg; do
    [ -e "$file" ] || { echo "::error::no packages in $ARTIFACTS"; exit 1; }
    name="$(basename "$file" .nupkg)"
    version="$(echo "$name" | grep -oE '[0-9]+\.[0-9]+\.[0-9]+(-.*)?$')"
    set -- "$@" "${name%".$version"}" "$version"
  done
fi

IDS=()
{
  echo '<Project Sdk="Microsoft.NET.Sdk">'
  echo '  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>'
  # A folder of its own: a package of the same version built earlier on this machine must not answer for this one.
  echo '    <RestorePackagesPath>packages</RestorePackagesPath><NuGetAudit>false</NuGetAudit></PropertyGroup>'
  echo '  <ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" />'
  while [ $# -gt 0 ]; do
    echo "    <PackageReference Include=\"$1\" Version=\"[$2]\" />"
    IDS+=("$1"); shift 2
  done
  echo '  </ItemGroup></Project>'
} > "$WORK/closure.csproj"

# A package that is in the directory comes from there only: a published one of the same version must not answer for it.
{
  echo "<configuration><packageSources><clear /><add key=\"built\" value=\"$ARTIFACTS\" /><add key=\"nuget\" value=\"https://api.nuget.org/v3/index.json\" /></packageSources>"
  echo '  <packageSourceMapping><clear /><packageSource key="nuget"><package pattern="*" /></packageSource><packageSource key="built">'
  echo '    <package pattern="the-directory-may-be-empty" />'
  for file in "$ARTIFACTS"/*.nupkg; do
    [ -e "$file" ] || continue
    echo "    <package pattern=\"$(basename "$file" .nupkg | sed -E 's/\.[0-9]+\.[0-9]+\.[0-9]+(-.*)?$//')\" />"
  done
  echo '  </packageSource></packageSourceMapping></configuration>'
} > "$WORK/nuget.config"

cat > "$WORK/Program.cs" <<'EOF'
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

var broken = new SortedSet<string>();
var (assemblies, references) = (0, 0);
foreach (var id in args)
{
    var path = Path.Combine(AppContext.BaseDirectory, id + ".dll");
    if (!File.Exists(path)) { broken.Add($"{id}: its assembly is not in the restored output"); continue; }
    assemblies++;
    var module = Assembly.LoadFrom(path).ManifestModule;
    using var pe = new PEReader(File.OpenRead(path));
    var reader = pe.GetMetadataReader();
    foreach (var handle in reader.AssemblyReferences)
    {
        references++;
        var name = reader.GetAssemblyReference(handle).GetAssemblyName();
        try { Assembly.Load(name); }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException)
        {
            broken.Add($"{id} was built against {name.Name} {name.Version}, which the dependencies it declares do not bring{Found(name.Name!)}");
        }
    }
    // Loading a type checks what it inherits and implements: an interface that gained a member fails here and nowhere else.
    try { module.Assembly.GetTypes(); }
    catch (ReflectionTypeLoadException ex)
    {
        foreach (var each in ex.LoaderExceptions) broken.Add($"{id}: {each!.Message.ReplaceLineEndings(" ")}");
    }
    for (var row = 1; row <= reader.GetTableRowCount(TableIndex.TypeRef); row++)
    {
        references++;
        var handle = MetadataTokens.TypeReferenceHandle(row);
        try { module.ResolveType(MetadataTokens.GetToken(handle)); }
        catch (Exception ex)
        {
            var type = reader.GetTypeReference(handle);
            broken.Add($"{id}: {reader.GetString(type.Namespace)}.{reader.GetString(type.Name)} is not in the dependencies it declares ({ex.GetType().Name})");
        }
    }
    // The members of a generic type are left out: they resolve only with arguments that meet the type's constraints. A generic
    // method is found whatever its arguments are.
    Type[] any = [.. Enumerable.Repeat(typeof(object), 16)];
    foreach (var handle in reader.MemberReferences)
    {
        if (reader.GetMemberReference(handle).Parent.Kind != HandleKind.TypeReference) continue;
        references++;
        try { module.ResolveMember(MetadataTokens.GetToken(handle), any, any); }
        catch (Exception ex)
        {
            var member = reader.GetMemberReference(handle);
            broken.Add($"{id}: {reader.GetString(reader.GetTypeReference((TypeReferenceHandle)member.Parent).Name)}.{reader.GetString(member.Name)} is not in the dependencies it declares ({(ex.InnerException ?? ex).GetType().Name})");
        }
    }
}
foreach (var line in broken) Console.WriteLine("::error::" + line);
Console.WriteLine($"{assemblies} assemblies, {references} references, {broken.Count} that their declared dependencies do not answer.");
return broken.Count == 0 && assemblies > 0 ? 0 : 1;

static string Found(string name)
{
    var path = Path.Combine(AppContext.BaseDirectory, name + ".dll");
    return File.Exists(path) ? $" (they bring {AssemblyName.GetAssemblyName(path).Version})" : "";
}
EOF

cd "$WORK"
dotnet build closure.csproj -c Release -o out -v q --nologo
dotnet out/closure.dll "${IDS[@]}"
