using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace AQRLiteHelper
{
    // Windows only. ADOFAI 3.4.2's UnityFileDialog.PickFolder can show a file picker.
    internal static class WindowsFolderPicker
    {
        private static readonly Guid FileOpenDialog = new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
        private static readonly Guid IFileDialog = new Guid("42F85136-DB7E-439C-85F1-E4075D135FC8");
        private static readonly Guid IShellItem = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
        private const int Cancelled = unchecked((int)0x800704C7);
        private const uint PickFolders = 0x20, ForceFileSystem = 0x40, NoChangeDir = 0x08, PathMustExist = 0x800;
        private const uint FileSystemPath = 0x80058000;

        public static Task<string?> PickAsync(string directory, string title)
        {
            // Unity may already have initialized COM as MTA. Keep the dialog on its
            // own STA and leave the owner's message pump running while it is modal.
            var owner = GetActiveWindow();
            var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    completion.SetResult(Show(owner, directory, title));
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            }) { IsBackground = true, Name = "AQR Folder Picker" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return completion.Task;
        }

        private static string? Show(IntPtr owner, string directory, string title)
        {
            Marshal.ThrowExceptionForHR(CoInitializeEx(IntPtr.Zero, 2)); // COINIT_APARTMENTTHREADED
            IntPtr dialog = IntPtr.Zero, initial = IntPtr.Zero, result = IntPtr.Zero, path = IntPtr.Zero;
            try
            {
                Marshal.ThrowExceptionForHR(CoCreateInstance(FileOpenDialog, IntPtr.Zero, 1, IFileDialog, out dialog));
                Marshal.ThrowExceptionForHR(Method<GetOptions>(dialog, 10)(dialog, out var options));
                Marshal.ThrowExceptionForHR(Method<SetOptions>(dialog, 9)(dialog,
                    options | PickFolders | ForceFileSystem | NoChangeDir | PathMustExist));
                Marshal.ThrowExceptionForHR(Method<SetTitle>(dialog, 17)(dialog, title));
                if (Directory.Exists(directory) && SHCreateItemFromParsingName(Path.GetFullPath(directory),
                        IntPtr.Zero, IShellItem, out initial) >= 0)
                {
                    Method<SetFolder>(dialog, 12)(dialog, initial);
                }

                var status = Method<ShowDialog>(dialog, 3)(dialog, owner);
                if (status == Cancelled)
                {
                    return null;
                }

                Marshal.ThrowExceptionForHR(status);
                Marshal.ThrowExceptionForHR(Method<GetResult>(dialog, 20)(dialog, out result));
                Marshal.ThrowExceptionForHR(Method<GetDisplayName>(result, 5)(result, FileSystemPath, out path));
                return Marshal.PtrToStringUni(path);
            }
            finally
            {
                if (path != IntPtr.Zero) Marshal.FreeCoTaskMem(path);
                if (result != IntPtr.Zero) Marshal.Release(result);
                if (initial != IntPtr.Zero) Marshal.Release(initial);
                if (dialog != IntPtr.Zero) Marshal.Release(dialog);
                CoUninitialize();
            }
        }

        // Use the Windows SDK IFileDialog / IShellItem slots directly: Unity Mono
        // does not need to generate COM wrappers. Slots include IUnknown (0–2).
        private static T Method<T>(IntPtr instance, int slot) where T : Delegate
        {
            var address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<T>(address);
        }

        private delegate int ShowDialog(IntPtr self, IntPtr owner);
        private delegate int SetOptions(IntPtr self, uint options);
        private delegate int GetOptions(IntPtr self, out uint options);
        private delegate int SetFolder(IntPtr self, IntPtr item);
        private delegate int SetTitle(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string title);
        private delegate int GetResult(IntPtr self, out IntPtr item);
        private delegate int GetDisplayName(IntPtr self, uint format, out IntPtr name);

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();
        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(IntPtr reserved, uint mode);
        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();
        [DllImport("ole32.dll")]
        private static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr obj);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr context, in Guid iid, out IntPtr item);
    }
}
