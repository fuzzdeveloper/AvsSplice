// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Runtime.InteropServices;
using System.Text;
using AvsSplice.Avs.Native;

namespace AvsSplice.Avs;

public sealed class AvisynthException(string message) : Exception(message);

/// <summary>
/// Owns an AviSynth+ script environment. Not thread-safe: use from one thread
/// (the frame-server host serialises all requests).
/// </summary>
public sealed unsafe class ScriptEnvironment : IDisposable
{
    private nint _env;

    public ScriptEnvironment()
    {
        _env = AvsNative.CreateScriptEnvironment(AvsConstants.InterfaceVersion);
        if (_env == 0)
            throw new AvisynthException(
                "Could not create an AviSynth+ script environment (interface " +
                $"{AvsConstants.InterfaceVersion}). Is 64-bit AviSynth+ 3.7.4 or newer installed?");
        var err = ErrorToString(AvsNative.GetError(_env));
        if (err != null)
        {
            AvsNative.DeleteScriptEnvironment(_env);
            _env = 0;
            throw new AvisynthException("AviSynth+ environment error: " + err);
        }
    }

    internal nint Handle => _env != 0 ? _env : throw new ObjectDisposedException(nameof(ScriptEnvironment));

    /// <summary>Evaluate a script file (via Import, UTF-8 filename). Returns its clip.</summary>
    public Clip ImportFile(string path)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (dir != null) SetWorkingDirectory(dir);
        using var result = InvokeRaw("Import", [Arg.Str(full), Arg.Bool(true)], [null, "utf8"]);
        return result.ToClip(this, "Import");
    }

    /// <summary>Evaluate script text. Relative paths resolve against <paramref name="workingDir"/>.</summary>
    public Clip Eval(string script, string? workingDir = null)
    {
        if (workingDir != null) SetWorkingDirectory(workingDir);
        using var result = InvokeRaw("Eval", [Arg.Str(script)], null);
        return result.ToClip(this, "Eval");
    }

    /// <summary>
    /// Evaluate statements without requiring the script to end with a clip, keeping the
    /// environment (so functions and variables stay defined). Errors still throw.
    /// </summary>
    public void EvalStatements(string script, string? workingDir = null)
    {
        if (workingDir != null) SetWorkingDirectory(workingDir);
        using var result = InvokeRaw("Eval", [Arg.Str(script)], null);
        if (AvsNative.ValIsError(result.Value) != 0)
            throw new AvisynthException(ErrorToString(AvsNative.GetAsError(result.Value)) ?? "Eval failed");
    }

    /// <summary>
    /// Invoke a filter on a clip with optional named args (string, int or bool values), returning a new clip.
    /// A null/empty name passes the value positionally.
    /// </summary>
    public Clip Invoke(string function, Clip input, params (string? Name, object Value)[] namedArgs)
    {
        var args = new List<Arg> { Arg.ClipArg(input) };
        var names = new List<string?> { null };
        foreach (var (n, v) in namedArgs)
        {
            args.Add(v switch
            {
                string str => Arg.Str(str),
                int i => Arg.Int(i),
                bool b => Arg.Bool(b),
                _ => throw new ArgumentException($"Unsupported argument type {v?.GetType().Name}"),
            });
            names.Add(n);
        }
        using var result = InvokeRaw(function, args, names);
        return result.ToClip(this, function);
    }

    public void SetWorkingDirectory(string dir)
    {
        var bytes = Utf8Z(dir);
        fixed (byte* p = bytes) AvsNative.SetWorkingDir(Handle, p);
        // Plugins (e.g. FFMS2 index files) often use the process CWD directly.
        Directory.SetCurrentDirectory(dir);
    }

    // ---- invoke plumbing ---------------------------------------------------

    internal readonly struct Arg
    {
        public readonly char Kind; public readonly string? S; public readonly bool B; public readonly int I; public readonly Clip? C;
        private Arg(char k, string? s = null, bool b = false, int i = 0, Clip? c = null) { Kind = k; S = s; B = b; I = i; C = c; }
        public static Arg Str(string s) => new('s', s: s);
        public static Arg Bool(bool b) => new('b', b: b);
        public static Arg Int(int i) => new('i', i: i);
        public static Arg ClipArg(Clip c) => new('c', c: c);
    }

    private sealed class OwnedValue(AvsValue value) : IDisposable
    {
        public AvsValue Value = value;
        public void Dispose() { AvsNative.ReleaseValue(Value); Value = AvsValue.Void; }

        public Clip ToClip(ScriptEnvironment env, string what)
        {
            if (AvsNative.ValIsError(Value) != 0)
                throw new AvisynthException(ErrorToString(AvsNative.GetAsError(Value)) ?? $"{what} failed");
            if (AvsNative.ValIsClip(Value) == 0)
                throw new AvisynthException($"{what} did not return a clip (did the script end with a clip, or 'return' one?)");
            var clip = AvsNative.TakeClip(Value, env.Handle);
            if (clip == 0) throw new AvisynthException($"{what}: could not take clip");
            return new Clip(env, clip);
        }
    }

    private OwnedValue InvokeRaw(string name, IReadOnlyList<Arg> all, IReadOnlyList<string?>? names)
    {
        int n = all.Count;

        // Keep every native buffer alive until the call returns.
        var handles = new List<GCHandle>();
        try
        {
            nint Pin(byte[] b) { var h = GCHandle.Alloc(b, GCHandleType.Pinned); handles.Add(h); return h.AddrOfPinnedObject(); }

            var values = new AvsValue[n];
            for (int i = 0; i < n; i++)
            {
                var a = all[i];
                values[i] = a.Kind switch
                {
                    's' => new AvsValue { Type = (short)'s', Pointer = Pin(Utf8Z(a.S!)) },
                    'b' => new AvsValue { Type = (short)'b', Boolean = (byte)(a.B ? 1 : 0) },
                    'i' => new AvsValue { Type = (short)'i', Integer = a.I },
                    'c' => ClipValue(a.C!),
                    _ => AvsValue.Void,
                };
            }

            nint[]? namePtrs = null;
            if (names != null)
            {
                namePtrs = new nint[n];
                for (int i = 0; i < n && i < names.Count; i++)
                    if (!string.IsNullOrEmpty(names[i])) namePtrs[i] = Pin(Utf8Z(names[i]!));
            }

            var nameBytes = Utf8Z(name);
            fixed (AvsValue* pv = values)
            fixed (nint* pn = namePtrs)
            fixed (byte* pName = nameBytes)
            {
                var arr = AvsValue.Array(pv, n);
                var result = AvsNative.Invoke(Handle, pName, arr, (byte**)pn);
                // Clip args were set via avs_set_to_clip (ref-counted): release them.
                for (int i = 0; i < n; i++) if (all[i].Kind == 'c') AvsNative.ReleaseValue(values[i]);
                return new OwnedValue(result);
            }
        }
        finally
        {
            foreach (var h in handles) h.Free();
        }
    }

    private static AvsValue ClipValue(Clip c)
    {
        AvsValue v = AvsValue.Void;
        AvsNative.SetToClip(&v, c.Handle);
        return v;
    }

    internal static byte[] Utf8Z(string s)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(s) + 1];
        Encoding.UTF8.GetBytes(s, bytes);
        return bytes;
    }

    /// <summary>AviSynth error messages are produced in the ANSI code page.</summary>
    internal static string? ErrorToString(nint p) => p == 0 ? null : Marshal.PtrToStringAnsi(p);

    public void Dispose()
    {
        if (_env != 0)
        {
            AvsNative.DeleteScriptEnvironment(_env);
            _env = 0;
        }
    }
}
