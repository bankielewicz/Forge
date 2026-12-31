using System;
using System.IO;

namespace Forge.Core.Tests;

// A new folder of one test beside the test program. The temporary folder of Windows can come with a short name such as
// RUNNER~1, and a path with a short name does not name a file exactly.
internal sealed class OwnFolder : IDisposable {
    public OwnFolder() {
        Path = Directory.CreateDirectory(System.IO.Path.Combine(AppContext.BaseDirectory, "made-by-tests", Guid.NewGuid().ToString("N"))).FullName;
    }

    public string Path { get; }

    public string this[string name] => System.IO.Path.Combine(Path, name);

    public string Write(string name, string text) {
        File.WriteAllText(this[name], text);
        return this[name];
    }

    // Only this folder, which this test made. A link in it goes away as a link. Nothing behind it is touched.
    public void Dispose() => Directory.Delete(Path, recursive: true);
}
