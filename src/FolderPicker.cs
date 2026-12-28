using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SidsPS5
{
    /// <summary>Janela do Windows para escolher uma pasta: o WPF desta versão do .NET não tem nenhuma.</summary>
    static class FolderPicker
    {
        const uint PickFolders = 0x20, ForceFileSystem = 0x40, FileSystemPath = 0x80058000;
        const int Cancelled = unchecked((int)0x800704C7);

        /// <summary>Caminho da pasta escolhida, ou null se o utilizador desistir.</summary>
        public static string Show(Window owner, string title)
        {
            var dialog = (IFileOpenDialog)new FileOpenDialog();
            IShellItem folder = null;
            try
            {
                dialog.SetOptions(dialog.GetOptions() | PickFolders | ForceFileSystem);
                dialog.SetTitle(title);
                var result = dialog.Show(new WindowInteropHelper(owner).Handle);
                if (result == Cancelled) return null;
                Marshal.ThrowExceptionForHR(result);
                folder = dialog.GetResult();
                return folder.GetDisplayName(FileSystemPath);
            }
            finally
            {
                if (folder != null) Marshal.ReleaseComObject(folder);
                Marshal.ReleaseComObject(dialog);
            }
        }

        [ComImport, Guid("dc1c5a9c-e88a-4dde-a5a1-60f82a20aef7")]
        class FileOpenDialog { }

        // O COM chama os métodos pela posição: os que não se usam estão cá só para guardar o lugar.
        [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes();
            void SetFileTypeIndex();
            void GetFileTypeIndex();
            void Advise();
            void Unadvise();
            void SetOptions(uint options);
            uint GetOptions();
            void SetDefaultFolder();
            void SetFolder();
            void GetFolder();
            void GetCurrentSelection();
            void SetFileName();
            void GetFileName();
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel();
            void SetFileNameLabel();
            IShellItem GetResult();
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler();
            void GetParent();
            [return: MarshalAs(UnmanagedType.LPWStr)] string GetDisplayName(uint kind);
        }
    }
}
