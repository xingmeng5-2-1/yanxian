using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

internal static class SetupShell {
    const UnmanagedType Wide=UnmanagedType.LPWStr;
    [ComImport,Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileDialog {
        [PreserveSig] int Show(IntPtr parent);
        void SetFileTypes();void SetFileTypeIndex();void GetFileTypeIndex();void Advise();void Unadvise();
        void SetOptions(uint opts);void GetOptions(out uint opts);
        void SetDefaultFolder();void SetFolder(IShellItem directory);void GetFolder();void GetCurrentSelection();
        void SetFileName();void GetFileName();void SetTitle([MarshalAs(Wide)] string text);
        void SetOkButtonLabel([MarshalAs(Wide)] string text);void SetFileNameLabel();
        void GetResult(out IShellItem item);
    }
    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem {
        void BindToHandler();void GetParent();void GetDisplayName(uint kind,out IntPtr buffer);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid id,out IShellItem item);
    static object Make(string clsid)=>Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(clsid),true));
    public static string Choose(IntPtr owner,string start){
        IShellItem result=null,initial=null;
        var dialog=(IFileDialog)Make("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
        try{
            dialog.GetOptions(out uint options);
            dialog.SetOptions(options|0x20u|0x40u|0x800u|0x02000000u|8u);
            dialog.SetTitle("选择「沿线」的上级目录或原安装目录");dialog.SetOkButtonLabel("选择文件夹");
            Guid id=typeof(IShellItem).GUID;
            if(!string.IsNullOrEmpty(start)&&Directory.Exists(start)&&SHCreateItemFromParsingName(start,IntPtr.Zero,ref id,out initial)>=0)
                dialog.SetFolder(initial);
            int hr=dialog.Show(owner);
            if(hr==unchecked((int)0x800704C7))return null;
            Marshal.ThrowExceptionForHR(hr);
            dialog.GetResult(out result);result.GetDisplayName(0x80058000u,out IntPtr value);
            try{return Marshal.PtrToStringUni(value);}finally{Marshal.FreeCoTaskMem(value);}
        }finally{
            if(result!=null)Marshal.ReleaseComObject(result);
            if(initial!=null)Marshal.ReleaseComObject(initial);
            Marshal.ReleaseComObject(dialog);
        }
    }

    [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLink {
        void GetPath([Out,MarshalAs(Wide)] StringBuilder path,int size,IntPtr find,uint flags);
        void GetIDList();void SetIDList();void GetDescription();void SetDescription([MarshalAs(Wide)] string value);
        void GetWorkingDirectory();void SetWorkingDirectory([MarshalAs(Wide)] string value);
        void GetArguments([Out,MarshalAs(Wide)] StringBuilder value,int length);void SetArguments();
        void GetHotkey();void SetHotkey();void GetShowCmd();void SetShowCmd();
        void GetIconLocation();void SetIconLocation([MarshalAs(Wide)] string icon,int index);
        void SetRelativePath();void Resolve();void SetPath([MarshalAs(Wide)] string path);
    }
    const string ClassLink="00021401-0000-0000-C000-000000000046";
    internal static bool Matches(string file,string exe){
        var link=(IShellLink)Make(ClassLink);
        try{
            if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)return false;
            ((IPersistFile)link).Load(file,0);
            var path=new StringBuilder(1024);var args=new StringBuilder(1024);
            link.GetPath(path,path.Capacity,IntPtr.Zero,4);link.GetArguments(args,args.Capacity);
            return string.Equals(path.ToString(),exe,StringComparison.OrdinalIgnoreCase)&&args.Length==0;
        }catch{return false;}finally{Marshal.ReleaseComObject(link);}
    }
    internal static string Link(string folder,string exe){
        if(string.IsNullOrEmpty(folder)||!Directory.Exists(folder))throw new IOException("未找到快捷方式目录。");
        // An in-place upgrade leaves existing shortcuts, including versioned ones, valid.
        foreach(var previous in Directory.EnumerateFiles(folder,"沿线*.lnk"))
            if(Matches(previous,exe))return previous;
        for(int i=1;i<=50;i++){
            var file=Path.Combine(folder,Installer.Folder+(i==1?"":" ("+i+")")+".lnk");
            if(File.Exists(file)||Directory.Exists(file)){
                if(Matches(file,exe))return file;
                continue;
            }
            var temp=Path.Combine(folder,"沿线-"+Guid.NewGuid().ToString("N")+".lnk");
            var link=(IShellLink)Make(ClassLink);
            try{
                link.SetPath(exe);link.SetWorkingDirectory(Path.GetDirectoryName(exe));
                link.SetIconLocation(exe,0);link.SetDescription("沿线 · 应用代理启动器");
                ((IPersistFile)link).Save(temp,true);
                if(!Matches(temp,exe))throw new IOException("快捷方式校验失败。");
                File.Move(temp,file);
                return file;
            }finally{
                Marshal.ReleaseComObject(link);
                try{if(File.Exists(temp))File.Delete(temp);}catch{}
            }
        }
        throw new IOException("同名快捷方式过多。");
    }
}
