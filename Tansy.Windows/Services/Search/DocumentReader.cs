using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.Json;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Search;

// Reads the words in a document. Windows already has a reader for each kind, which it uses to
// search inside files, so PDF, Word and PowerPoint files need no extra libraries.
public static class DocumentReader
{
    private const long LargestFileSize = 200L * 1024 * 1024;
    private static readonly string[] PlainTextExtensions = [".txt", ".md", ".csv", ".json", ".xml", ".py", ".r", ".rmd", ".sql", ".cs", ".java", ".js", ".ts", ".css", ".log"];

    private static readonly string[] WindowsReadableExtensions = [".pdf", ".docx", ".doc", ".pptx", ".ppt", ".xlsx", ".xls", ".rtf", ".html", ".htm"];

    // Empty when the document has no text, such as a scan.
    public static async Task<string> ReadAsync(string filePath, int longest, CancellationToken cancellationToken)
    {
        if (new FileInfo(filePath).Length > LargestFileSize)
        {
            throw new IOException("the file is too large to read.");
        }

        string extension = Path.GetExtension(filePath).ToLowerInvariant();
        if (extension == ".ipynb")
        {
            return Shorten(ReadNotebook(await File.ReadAllTextAsync(filePath, cancellationToken)), longest);
        }
        if (PlainTextExtensions.Contains(extension))
        {
            return Shorten(await File.ReadAllTextAsync(filePath, cancellationToken), longest);
        }
        if (!WindowsReadableExtensions.Contains(extension))
        {
            throw new NotSupportedException($"{extension} files have no text to read.");
        }
        return await ReadWithWindowsAsync(filePath, extension, longest, cancellationToken);
    }

    private static string Shorten(string text, int longest) => text.Length > longest ? text[..longest] : text;

    private static string ReadNotebook(string json)
    {
        using JsonDocument notebook = JsonDocument.Parse(json);
        IEnumerable<string> cells = notebook.RootElement.GetProperty("cells").EnumerateArray().Select(cell =>
        {
            JsonElement source = cell.GetProperty("source");
            return source.ValueKind == JsonValueKind.Array
                ? string.Concat(source.EnumerateArray().Select(line => line.GetString()))
                : source.GetString() ?? "";
        });
        return string.Join(Environment.NewLine + Environment.NewLine, cells);
    }

    // ── The readers that come with Windows ────────────────────────────

    private static Task<string> ReadWithWindowsAsync(string filePath, string extension, int longest, CancellationToken cancellationToken)
    {
        // Some of them only work on a thread of the kind that windows use.
        TaskCompletionSource<string> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try
            {
                completion.SetResult(ReadWithFilter(filePath, extension, longest, cancellationToken));
            }
            catch (Exception exception)
            {
                TansyWindowsLogger.LogException("DocumentReader.ReadWithWindowsAsync", exception);
                completion.SetException(new IOException($"Windows couldn't read the text in {Path.GetFileName(filePath)}.", exception));
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
    }

    private static string ReadWithFilter(string filePath, string extension, int longest, CancellationToken cancellationToken)
    {
        IFilter filter = CreateFilter(extension);
        IStream? stream = null;
        try
        {
            Marshal.ThrowExceptionForHR(SHCreateStreamOnFileEx(filePath, 0x20, 0, false, null, out stream));
            if (filter is IInitializeWithStream streamReader)
            {
                streamReader.Initialize(stream, 0);
            }
            else
            {
                ((IPersistStream)filter).Load(stream);
            }

            const uint everyParagraphAndLine = 0x1 | 0x2 | 0x4 | 0x10;
            Marshal.ThrowExceptionForHR(filter.Init(everyParagraphAndLine, 0, IntPtr.Zero, out _));
            return ReadChunks(filter, longest, cancellationToken);
        }
        finally
        {
            Marshal.FinalReleaseComObject(filter);
            if (stream is not null)
            {
                Marshal.FinalReleaseComObject(stream);
            }
        }
    }

    private static string ReadChunks(IFilter filter, int longest, CancellationToken cancellationToken)
    {
        const int endOfChunks = unchecked((int)0x80041700);
        const int mostFailures = 50;
        StringBuilder text = new();
        int failureCount = 0;
        while (text.Length < longest && failureCount < mostFailures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int result = filter.GetChunk(out StatChunk chunk);
            if (result == endOfChunks)
            {
                break;
            }
            if (result < 0)
            {
                failureCount += 1;
                continue;
            }

            const int textChunk = 1;
            if (chunk.Flags != textChunk)
            {
                continue;
            }

            const int noBreak = 0;
            if (chunk.BreakType != noBreak && text.Length > 0)
            {
                text.Append(chunk.BreakType == 1 ? " " : Environment.NewLine);
            }

            while (text.Length < longest)
            {
                const int bufferLength = 4096;
                char[] buffer = new char[bufferLength];
                uint length = bufferLength;
                if (filter.GetText(ref length, buffer) < 0 || length == 0)
                {
                    break;
                }
                text.Append(buffer, 0, (int)Math.Min(length, bufferLength));
            }
        }
        return Shorten(text.ToString().Replace("\0", "").Trim(), longest);
    }

    private static IFilter CreateFilter(string extension)
    {
        string handler = ReadDefaultValue($@"{extension}\PersistentHandler")
            ?? throw new NotSupportedException($"Windows has no text reader for {extension} files.");
        string filterClass = ReadDefaultValue($@"CLSID\{handler}\PersistentAddinsRegistered\{typeof(IFilter).GUID:B}")
            ?? throw new NotSupportedException($"Windows has no text reader for {extension} files.");
        return (IFilter)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(filterClass), throwOnError: true)!)!;
    }

    private static string? ReadDefaultValue(string keyPath)
    {
        using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(keyPath);
        return key?.GetValue(null) as string;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateStreamOnFileEx(string file, uint mode, uint attributes, bool create, IStream? template, out IStream stream);

    [StructLayout(LayoutKind.Sequential)]
    private struct StatChunk
    {
        public uint Id;
        public int BreakType;
        public int Flags;
        public uint Locale;
        public Guid PropertySet;
        public IntPtr PropertyKind;
        public IntPtr PropertyName;
        public uint SourceId;
        public uint SourceStart;
        public uint SourceLength;
    }

    [ComImport, Guid("89BCB740-6119-101A-BCB7-00DD010655AF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFilter
    {
        [PreserveSig] int Init(uint options, uint attributeCount, IntPtr attributes, out uint flags);
        [PreserveSig] int GetChunk(out StatChunk chunk);
        [PreserveSig] int GetText(ref uint length, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] char[] buffer);
        [PreserveSig] int GetValue(out IntPtr value);
        [PreserveSig] int BindRegion(IntPtr region, ref Guid interfaceId, out IntPtr result);
    }

    [ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithStream
    {
        void Initialize(IStream stream, uint mode);
    }

    [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistStream
    {
        void GetClassID(out Guid classId);
        [PreserveSig] int IsDirty();
        void Load(IStream stream);
        void Save(IStream stream, bool clearDirty);
        void GetSizeMax(out long size);
    }
}
