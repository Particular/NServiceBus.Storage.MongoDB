#nullable enable

namespace NServiceBus.Storage.MongoDB.Tests;

using System.IO;
using System.Reflection;
using System.Runtime.Loader;

// BSON class maps and serializers are process-wide, so scenarios that register their own load a separate copy of the driver and the persistence.
sealed class IsolatedLoadContext(string name, string directory) : AssemblyLoadContext(name, isCollectible: true)
{
    protected override Assembly? Load(AssemblyName assemblyName) =>
        assemblyName.Name is "MongoDB.Bson" or "MongoDB.Driver" or "NServiceBus.Storage.MongoDB"
            ? LoadFromAssemblyPath(Path.Combine(directory, assemblyName.Name + ".dll"))
            : null;
}
