using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace DesktopHost.Files;

/// <summary>
/// The macOS move to the person's Trash through <c>-[NSFileManager trashItemAtURL:resultingItemURL:error:]</c>, called by way of
/// the Objective-C runtime (no native helper). The system records where the item came from, so Finder's «Put Back» works, and
/// the call needs no Automation permission, which an AppleEvent to Finder would ask the person for on first use.
/// </summary>
[SupportedOSPlatform("macos")]
internal static partial class MacTrash
{
    private const string ObjC = "/usr/lib/libobjc.dylib";
    private const string Foundation = "/System/Library/Frameworks/Foundation.framework/Foundation";

    // Foundation's error domain for a file operation, and the two codes that mean «this volume cannot keep it» rather than «refused».
    private const long NsFeatureUnsupportedError = 3328;
    private const long NsFileWriteVolumeReadOnlyError = 642;

    /// <summary>Moves <paramref name="fullPath"/> to the Trash and returns where the system put it.</summary>
    public static string Move(string fullPath)
    {
        // Foundation is loaded by the process that runs a UI; a host without one has to load it before its classes exist.
        NativeLibrary.Load(Foundation);

        var pool = objc_autoreleasePoolPush();
        try
        {
            var nsUrl = objc_getClass("NSURL");
            var nsFileManager = objc_getClass("NSFileManager");

            // The path goes in as the bytes the volume keeps. fileURLWithPath: decomposes the name (é → e + accent), which APFS and HFS+ open
            // all the same; FAT and exFAT compare what is stored, so a composed name written there — what Windows writes — was «not found».
            var url = UrlOfStored(nsUrl, StoredSpelling(fullPath), IsFolder(fullPath));
            var manager = SendPtr(nsFileManager, Selector("defaultManager"));
            if (url == 0 || manager == 0)
                throw new TrashException(TrashException.Refused, "The system could not describe this item to the Trash.");

            nint resulting = 0;
            nint error = 0;
            var ok = SendTrash(manager, Selector("trashItemAtURL:resultingItemURL:error:"), url, ref resulting, ref error);
            if (ok == 0)
                throw ToException(error);

            return resulting == 0 ? fullPath : StringOf(SendPtr(resulting, Selector("path"))) ?? fullPath;
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    private static TrashException ToException(nint error)
    {
        if (error == 0)
            return new TrashException(TrashException.Refused, "The Trash did not take the item.");
        var code = SendLong(error, Selector("code"));
        var text = StringOf(SendPtr(error, Selector("localizedDescription"))) ?? "The Trash did not take the item.";
        var reason = code is NsFeatureUnsupportedError or NsFileWriteVolumeReadOnlyError
            ? TrashException.NotRecyclable
            : TrashException.Refused;
        return new TrashException(reason, text);
    }

    /// <summary>
    /// The full path as the volume keeps it, asked of the item itself: a folder's listing decomposes the names of a FAT volume, so it does
    /// not say which spelling is stored. The path as given when the volume does not answer.
    /// </summary>
    private static string StoredSpelling(string fullPath)
    {
        var request = new AttributeList { BitmapCount = 5, CommonAttributes = FullPathAttribute };
        var answer = new byte[8192];
        if (getattrlist(fullPath, ref request, answer, (nuint)answer.Length, NoFollow) != 0) return fullPath;
        // The whole length, then a reference to the text: its offset from the reference, and its length with the closing zero.
        var start = 4 + BitConverter.ToInt32(answer, 4);
        var length = BitConverter.ToInt32(answer, 8) - 1;
        return start < 12 || length <= 0 || start + length > answer.Length ? fullPath : Encoding.UTF8.GetString(answer, start, length);
    }

    private const uint FullPathAttribute = 0x08000000;   // ATTR_CMN_FULLPATH
    private const uint NoFollow = 1;                     // FSOPT_NOFOLLOW

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeList
    {
        public ushort BitmapCount;
        public ushort Reserved;
        public uint CommonAttributes, VolumeAttributes, DirectoryAttributes, FileAttributes, ForkAttributes;
    }

    [LibraryImport("libSystem.dylib", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int getattrlist(string path, ref AttributeList attributes, [Out] byte[] answer, nuint size, uint options);

    /// <summary>A link to a folder is an item of its own: it goes to the Trash, not what it leads to.</summary>
    private static bool IsFolder(string fullPath) => Directory.Exists(fullPath) && new DirectoryInfo(fullPath).LinkTarget is null;

    private static nint UrlOfStored(nint nsUrl, string storedPath, bool isDirectory)
    {
        var utf8 = Marshal.StringToCoTaskMemUTF8(storedPath);
        try
        {
            return SendUrl(nsUrl, Selector("fileURLWithFileSystemRepresentation:isDirectory:relativeToURL:"), utf8, isDirectory ? (byte)1 : (byte)0, 0);
        }
        finally { Marshal.FreeCoTaskMem(utf8); }
    }

    private static string? StringOf(nint nsString)
    {
        if (nsString == 0) return null;
        var utf8 = SendPtr(nsString, Selector("UTF8String"));
        return utf8 == 0 ? null : Marshal.PtrToStringUTF8(utf8);
    }

    private static nint Selector(string name) => sel_registerName(name);

    // objc_msgSend is one function with a signature per call: each shape this file uses gets its own declaration.
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(ObjC)]
    private static partial nint objc_autoreleasePoolPush();

    [LibraryImport(ObjC)]
    private static partial void objc_autoreleasePoolPop(nint pool);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint SendPtr(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint SendUrl(nint receiver, nint selector, nint path, byte isDirectory, nint relativeTo);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial long SendLong(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial byte SendTrash(nint receiver, nint selector, nint url, ref nint resultingUrl, ref nint error);
}
