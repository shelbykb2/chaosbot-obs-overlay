using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Overlay;

// Windows DPAPI binds credentials to the current Windows user. Keys never leave this service.
public sealed class Vault {
    readonly string path;
    readonly object gate = new();
    JsonObject values = new();
    public Vault(string path) {
        this.path = path;
        if (File.Exists(path)) {
            try {
                var plain = Transform(File.ReadAllBytes(path), false);
                try { values = JsonNode.Parse(Encoding.UTF8.GetString(plain))!.AsObject(); }
                finally { CryptographicOperations.ZeroMemory(plain); }
            } catch { throw new InvalidOperationException("The saved credentials could not be unlocked for this Windows user."); }
        }
    }
    public string Get(string key) { lock(gate) return values[key]?.GetValue<string>() ?? ""; }
    public void Set(string key, string value) {
        lock (gate) {
            var next = values.DeepClone().AsObject();
            next[key] = value;
            Persist(next);
            values = next;
        }
    }
    public void SetMany(Dictionary<string, string> changes) {
        lock (gate) {
            var next = values.DeepClone().AsObject();
            foreach (var (key, val) in changes) next[key] = val;
            Persist(next);
            values = next;
        }
    }
    void Persist(JsonObject snapshot) {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var plain = Encoding.UTF8.GetBytes(snapshot.ToJsonString());
        try {
            File.WriteAllBytes(temp, Transform(plain, true));
            File.Move(temp, path, true);
        } finally {
            CryptographicOperations.ZeroMemory(plain);
            if (File.Exists(temp)) try { File.Delete(temp); } catch { }
        }
    }
    [StructLayout(LayoutKind.Sequential)] struct Blob { public int Length; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr value);
    static unsafe byte[] Transform(byte[] data, bool protect) {
        var input = new Blob { Length = data.Length, Data = Marshal.AllocHGlobal(data.Length) };
        Blob output = default;
        try {
            Marshal.Copy(data, 0, input.Data, data.Length);
            var ok = protect ? CryptProtectData(ref input, "ChaosBot Overlay", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output) : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var result = new byte[output.Length]; Marshal.Copy(output.Data, result, 0, result.Length); return result;
        } finally {
            if (input.Data != IntPtr.Zero) {
                if (input.Length > 0) NativeMemory.Clear((void*)input.Data, (nuint)input.Length);
                Marshal.FreeHGlobal(input.Data);
            }
            if (output.Data != IntPtr.Zero) {
                if (!protect && output.Length > 0) NativeMemory.Clear((void*)output.Data, (nuint)output.Length);
                LocalFree(output.Data);
            }
        }
    }
}
