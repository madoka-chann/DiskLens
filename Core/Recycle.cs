using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
namespace DiskLens
{
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperation
    {
        void Advise(IProgressGuard sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr props);
        void SetOwnerWindow(IntPtr hwnd);
        void ApplyPropertiesToItem(IntPtr item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IntPtr src, string newName, IntPtr sink);
        void RenameItems(IntPtr src, string newName);
        void MoveItem(IntPtr src, IntPtr dest, string newName, IntPtr sink);
        void MoveItems(IntPtr src, IntPtr dest);
        void CopyItem(IntPtr src, IntPtr dest, string newName, IntPtr sink);
        void CopyItems(IntPtr src, IntPtr dest);
        void DeleteItem(IntPtr item, IProgressGuard sink);
        void DeleteItems(IntPtr items);
        void NewItem(IntPtr dest, uint attrs, string name, string template, IntPtr sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IProgressGuard
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint f, IntPtr item, IntPtr name);
        [PreserveSig] int PostRenameItem(uint f, IntPtr item, IntPtr name, int result, IntPtr newItem);
        [PreserveSig] int PreMoveItem(uint f, IntPtr item, IntPtr dest, IntPtr name);
        [PreserveSig] int PostMoveItem(uint f, IntPtr item, IntPtr dest, IntPtr name, int result, IntPtr newItem);
        [PreserveSig] int PreCopyItem(uint f, IntPtr item, IntPtr dest, IntPtr name);
        [PreserveSig] int PostCopyItem(uint f, IntPtr item, IntPtr dest, IntPtr name, int result, IntPtr newItem);
        [PreserveSig] int PreDeleteItem(uint f, IntPtr item);
        [PreserveSig] int PostDeleteItem(uint f, IntPtr item, int result, IntPtr newItem);
        [PreserveSig] int PreNewItem(uint f, IntPtr dest, IntPtr name);
        [PreserveSig] int PostNewItem(uint f, IntPtr dest, IntPtr name, IntPtr template, uint attrs, int result, IntPtr newItem);
        [PreserveSig] int UpdateProgress(uint total, uint current);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public class RecycleGuard : IProgressGuard
    {
        internal volatile bool Allowed, Completed;
        internal CancellationToken Token;
        public int StartOperations()
        {
            return 0;
        }
        public int FinishOperations(int result)
        {
            return 0;
        }
        public int PreRenameItem(uint f, IntPtr item, IntPtr name)
        {
            return 0;
        }
        public int PostRenameItem(uint f, IntPtr item, IntPtr name, int result, IntPtr newItem)
        {
            return 0;
        }
        public int PreMoveItem(uint f, IntPtr item, IntPtr dest, IntPtr name)
        {
            return 0;
        }
        public int PostMoveItem(uint f, IntPtr item, IntPtr dest, IntPtr name, int result, IntPtr newItem)
        {
            return 0;
        }
        public int PreCopyItem(uint f, IntPtr item, IntPtr dest, IntPtr name)
        {
            return 0;
        }
        public int PostCopyItem(uint f, IntPtr item, IntPtr dest, IntPtr name, int result, IntPtr newItem)
        {
            return 0;
        }
        public int PreDeleteItem(uint f, IntPtr item)
        {
            Allowed = !Token.IsCancellationRequested && (f & 0x80) != 0;
            return Allowed ? 0 : unchecked((int)0x80004004);
        }
        public int PostDeleteItem(uint f, IntPtr item, int result, IntPtr newItem)
        {
            Completed = result >= 0;
            return 0;
        }
        public int PreNewItem(uint f, IntPtr dest, IntPtr name)
        {
            return 0;
        }
        public int PostNewItem(uint f, IntPtr dest, IntPtr name, IntPtr template, uint attrs, int result, IntPtr newItem)
        {
            return 0;
        }
        public int UpdateProgress(uint total, uint current)
        {
            return Token.IsCancellationRequested ? unchecked((int)0x80004004) : 0;
        }
        public int ResetTimer()
        {
            return 0;
        }
        public int PauseTimer()
        {
            return 0;
        }
        public int ResumeTimer()
        {
            return 0;
        }
    }
    internal static class Recycle
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IntPtr item);
        public static void Move(string p, CancellationToken token)
        {
            if (p.Length <= 3 || !F.Eq(p, Io.Full(p)) || !Win.Plain(F.Dir(p)) || new DriveInfo(p.Substring(0, 1)).DriveType != DriveType.Fixed)
                throw new IOException(L.T("此位置没有可验证的系统回收站。", "No verifiable Recycle Bin for this location."));
            Exception error = null;
            var thread = new Thread(delegate ()
            {
                IFileOperation op = null;
                IntPtr item = IntPtr.Zero;
                try
                {
                    token.ThrowIfCancellationRequested();
                    Guid iid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
                    SHCreateItemFromParsingName(p, IntPtr.Zero, ref iid, out item);
                    op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09")));
                    var guard = new RecycleGuard { Token = token };
                    op.SetOperationFlags(0x00080000 | 0x20000000 | 0x00100000 | 0x0400 | 0x2000 | 0x0004 | 0x4000 | 0x0010);
                    uint cookie;
                    op.Advise(guard, out cookie);
                    try
                    {
                        op.DeleteItem(item, null);
                        op.PerformOperations();
                    }
                    finally { op.Unadvise(cookie); }
                    bool aborted;
                    op.GetAnyOperationsAborted(out aborted);
                    if (aborted || !guard.Allowed || !guard.Completed || File.Exists(p) || Directory.Exists(p))
                        throw new IOException(L.T("没有完成回收站操作。", "Recycle operation was not confirmed.") + " (" + aborted + "/" + guard.Allowed + "/" + guard.Completed + ")");
                }
                catch (Exception ex) { error = ex; }
                finally { if (item != IntPtr.Zero) Marshal.Release(item); if (op != null) Marshal.FinalReleaseComObject(op); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error != null)
                throw error;
        }
    }
}
