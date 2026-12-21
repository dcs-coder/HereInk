using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace HereInk
{
    // Only the already-running app installs an approved download. The new
    // instance can acknowledge startup and wait, never install a path from argv.
    internal static class UpdateInstaller
    {
        private const string Exe="圈这里.exe", Restart="--hereink-restart";
        private const string Signal=@"Local\HereInk.Update.";
        private const int Limit=16*1024*1024;
        private static readonly string[] Names={"使用说明.txt","练习一下.html","LICENSE",Exe};

        internal static void Start(byte[] verifiedZip,Version version,string digest,bool waiting)
        {
            var app=Assembly.GetExecutingAssembly();
            if(!String.Equals(Path.GetFileName(app.Location),Exe,StringComparison.OrdinalIgnoreCase))
                throw new IOException("请从原名为圈这里.exe的程序更新。");
            string folder=Path.GetDirectoryName(app.Location);
            Install(folder,app.GetName().Version,verifiedZip,version,digest,delegate(string id) {
                Launch(folder,id,waiting);
            });
        }

        private static void CheckAssembly(string path,Version version)
        {
            var name=AssemblyName.GetAssemblyName(path);
            var info=FileVersionInfo.GetVersionInfo(path);
            if(name.Name!="圈这里" || name.Version!=version || info.ProductName!="HereInk" ||
               info.OriginalFilename!=Exe || info.FileVersion!=version.ToString(4))
                throw new InvalidDataException("程序名称或版本与发布信息不符。");
        }

        private static void CheckFile(string path,int index,Version version)
        {
            var attrs=File.GetAttributes(path);
            if((attrs&(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.ReadOnly))!=0)
                throw new IOException("请在独立、可写的画笔目录中更新。");
            if(Names[index]==Exe) { CheckAssembly(path,version); return; }
            // A portable copy may sit beside a different project's LICENSE.
            string marker=Names[index]=="LICENSE" ? "HereInk contributors" : "圈这里";
            if(new FileInfo(path).Length>Limit || !File.ReadAllText(path).Contains(marker))
                throw new IOException("存在不属于圈这里的同名文件，请在独立文件夹中更新。");
        }

        private static void Stage(byte[] zip,Version version,string digest,string stem)
        {
            if(zip==null || zip.Length==0 || zip.Length>Limit) throw new InvalidDataException();
            using(var sha=SHA256.Create()) {
                string got=BitConverter.ToString(sha.ComputeHash(zip)).Replace("-","");
                if(!String.Equals(got,digest,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("更新包校验失败。");
            }
            using(var archive=new ZipArchive(new MemoryStream(zip,false),ZipArchiveMode.Read,false,new UTF8Encoding(false,true))) {
                if(archive.Entries.Count!=Names.Length) throw new InvalidDataException("更新包文件数量错误。");
                var seen=new bool[Names.Length];
                var buffer=new byte[32768];
                long remaining=Limit;
                foreach(var entry in archive.Entries) {
                    int i=Array.IndexOf(Names,entry.FullName);
                    if(i<0 || seen[i] || entry.Length<=0 || entry.Length>remaining)
                        throw new InvalidDataException("更新包包含无效文件。");
                    seen[i]=true;
                    remaining-=entry.Length;
                    // Derive the path exclusively from the local slot number.
                    string path=stem+i+".new";
                    using(var input=entry.Open())
                    using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        int n;
                        while((n=input.Read(buffer,0,buffer.Length))!=0) {
                            if(output.Length+n>entry.Length) throw new InvalidDataException();
                            output.Write(buffer,0,n);
                        }
                        if(output.Length!=entry.Length) throw new InvalidDataException();
                        output.Flush(true);
                    }
                    CheckFile(path,i,version);
                }
            }
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool MoveFileEx(string from,string to,int flags);

        private static void Remove(string file)
        {
            try { File.Delete(file); }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
        }

        private static string Stem(string folder,string id) { return Path.Combine(folder,".HereInk-"+id+"-"); }

        // The executable is exchanged last. Keep original files on the same
        // volume until the new instance has entered its managed entry point.
        internal static void Install(string folder,Version current,byte[] zip,Version next,string digest,Action<string> launch)
        {
            if(next==null || next<=current || next.Revision!=0) throw new InvalidDataException("不是较新的正式版本。");
            string id=Guid.NewGuid().ToString("N"), stem=Stem(folder,id);
            var existed=new bool[Names.Length];
            int done=0;
            try {
                Stage(zip,next,digest,stem);
                for(int i=0;i<Names.Length;i++) {
                    string path=Path.Combine(folder,Names[i]);
                    existed[i]=File.Exists(path);
                    if(existed[i] || Names[i]==Exe) CheckFile(path,i,current);
                }
                for(int i=0;i<Names.Length;i++) {
                    string dest=Path.Combine(folder,Names[i]);
                    if(existed[i]) File.Replace(stem+i+".new",dest,stem+i+".old");
                    else File.Move(stem+i+".new",dest);
                    done++;
                }
                launch(id);
            }
            catch(Exception error) {
                bool restored=true;
                for(int i=done-1;i>=0;i--) {
                    string dest=Path.Combine(folder,Names[i]);
                    // File.Replace would request write access to the old,
                    // still-running image. Renaming only needs delete access.
                    if(existed[i]) {
                        if(!MoveFileEx(stem+i+".old",dest,1|8)) restored=false;
                    } else Remove(dest);
                }
                if(!restored) throw new IOException("部分文件无法恢复，已在原目录保留 .HereInk- 开头的备份。",error);
                throw;
            }
            finally {
                for(int i=0;i<Names.Length;i++) Remove(stem+i+".new");
            }
            for(int i=0;i<Names.Length-1;i++) Remove(stem+i+".old");
        }

        private static void Launch(string folder,string id,bool waiting)
        {
            using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,Signal+id))
            using(var self=Process.GetCurrentProcess()) {
                var start=new ProcessStartInfo(Path.Combine(folder,Exe)) {
                    UseShellExecute=false,WorkingDirectory=folder,
                    Arguments=Restart+" "+self.Id+" "+id+(waiting ? " --wait-skydive" : " --quiet")
                };
                using(var next=Process.Start(start)) {
                    if(next==null || !ready.WaitOne(8000) || next.HasExited)
                        throw new IOException("新版本未能启动。");
                }
            }
        }

        // Call before creating the single-instance mutex. No package or
        // destination is ever read from the command line.
        internal static bool WaitForPrevious(string[] args)
        {
            if(args.Length==0 || args[0]!=Restart) return true;
            int pid; Guid token;
            if(args.Length!=4 || !Int32.TryParse(args[1],out pid) || pid<=0 ||
                !Guid.TryParseExact(args[2],"N",out token) ||
                (args[3]!="--wait-skydive" && args[3]!="--quiet")) return false;
            string id=token.ToString("N");
            try {
                using(var ready=EventWaitHandle.OpenExisting(Signal+id))
                using(var old=Process.GetProcessById(pid)) {
                    ready.Set();
                    if(!old.WaitForExit(30000)) return false;
                }
            } catch(Exception) { return false; }
            try {
                var app=Assembly.GetExecutingAssembly();
                int index=Names.Length-1;
                string backup=Stem(Path.GetDirectoryName(app.Location),id)+index+".old";
                var prior=AssemblyName.GetAssemblyName(backup).Version;
                if(prior<app.GetName().Version) { CheckFile(backup,index,prior); Remove(backup); }
            } catch(Exception) { /* A locked backup must not block startup. */ }
            return true;
        }
    }
}
