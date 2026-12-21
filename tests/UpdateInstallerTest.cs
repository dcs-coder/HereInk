// Offline checks. Fixtures are metadata-only test executables in a fresh
// temporary directory. None of them are launched or registered with Windows.
using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;

namespace HereInk
{
    internal static class UpdateInstallerTest
    {
        private static readonly Version Old=new Version(1,0,0,0), Next=new Version(1,1,0,0);
        private static readonly string[] Names={"圈这里.exe","使用说明.txt","练习一下.html","LICENSE"};
        private static int count;

        private static void Check(bool ok,string text)
        {
            if(!ok) throw new Exception(text);
            count++;
        }

        private static string Hash(byte[] data)
        {
            using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","");
        }

        private static byte[] Fixture(string dir,Version version,string product)
        {
            var name=new AssemblyName("圈这里") { Version=version };
            var assembly=AppDomain.CurrentDomain.DefineDynamicAssembly(name,AssemblyBuilderAccess.Save,dir);
            assembly.DefineVersionInfoResource(product,version.ToString(),"","","");
            var mod=assembly.DefineDynamicModule("main",Names[0]);
            var type=mod.DefineType("Fixture",TypeAttributes.Public);
            var main=type.DefineMethod("Main",MethodAttributes.Static|MethodAttributes.Public,typeof(void),Type.EmptyTypes);
            main.GetILGenerator().Emit(OpCodes.Ret);
            type.CreateType();
            assembly.SetEntryPoint(main,PEFileKinds.WindowApplication);
            assembly.Save(Names[0]);
            return File.ReadAllBytes(Path.Combine(dir,Names[0]));
        }

        private static byte[] Archive(byte[] exe,string last="LICENSE",bool oversized=false)
        {
            using(var stream=new MemoryStream()) {
                using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true,Encoding.UTF8)) {
                    for(int i=0;i<Names.Length;i++) {
                        string name=i==3 ? last : Names[i];
                        if(name==null) continue;
                        using(var file=zip.CreateEntry(name).Open()) {
                            byte[] bytes=i==0 ? exe : Encoding.UTF8.GetBytes("圈这里 HereInk contributors NEW");
                            file.Write(bytes,0,bytes.Length);
                            if(oversized && i==3) {
                                byte[] block=new byte[65536];
                                for(int j=0;j<256;j++) file.Write(block,0,block.Length);
                            }
                        }
                    }
                }
                return stream.ToArray();
            }
        }

        private static void Rejected(string folder,byte[] zip,Version next,string digest=null,bool simulateLaunchFailure=false)
        {
            string[] before=Array.ConvertAll(Names,n=>Hash(File.ReadAllBytes(Path.Combine(folder,n))));
            bool failed=false,launched=false;
            try {
                UpdateInstaller.Install(folder,Old,zip,next,digest??Hash(zip),delegate {
                    launched=true;
                    if(simulateLaunchFailure) throw new IOException("Test failure");
                });
            }
            catch(IOException) { failed=true; }
            catch(InvalidDataException) { failed=true; }
            catch(UnauthorizedAccessException) { failed=true; }
            catch(BadImageFormatException) { failed=true; }
            Check(failed && launched==simulateLaunchFailure,"Unexpected acceptance or launch");
            for(int i=0;i<Names.Length;i++)
                Check(before[i]==Hash(File.ReadAllBytes(Path.Combine(folder,Names[i]))),"Rollback "+Names[i]);
            Check(Directory.GetFiles(folder).Length==Names.Length,"Unexpected staging files");
        }

        public static int Main()
        {
            string folder=Path.Combine(Path.GetTempPath(),"HereInk-Test-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try {
                Check(UpdateInstaller.WaitForPrevious(new[]{"--quiet"}),"Normal startup");
                Check(!UpdateInstaller.WaitForPrevious(new[]{"--hereink-restart","1","../file","--quiet"}),"Restart token");
                Check(!UpdateInstaller.WaitForPrevious(new[]{"--hereink-restart","1",Guid.NewGuid().ToString("N"),"--quiet"}),"Missing parent");
                byte[] newer=Fixture(folder,Next,"HereInk");
                byte[] foreign=Fixture(folder,Next,"Other");
                byte[] older=Fixture(folder,Old,"HereInk");
                byte[] zip=Archive(newer);
                for(int i=1;i<Names.Length;i++) File.WriteAllText(Path.Combine(folder,Names[i]),"圈这里 HereInk contributors OLD");
                Rejected(folder,zip,Next,new string('0',64));
                Rejected(folder,zip,Old);
                Rejected(folder,zip,new Version(0,9,0,0));
                Rejected(folder,Archive(older),Next);
                Rejected(folder,Archive(foreign),Next);
                Rejected(folder,Archive(new byte[]{1,2,3}),Next);
                Rejected(folder,Archive(newer,null),Next);
                Rejected(folder,Archive(newer,Names[0]),Next);
                Rejected(folder,Archive(newer,"../LICENSE"),Next);
                Rejected(folder,Archive(newer,"LICENSE",true),Next);
                string license=Path.Combine(folder,Names[3]);
                File.WriteAllText(license,"Unrelated project");
                Rejected(folder,zip,Next);
                File.WriteAllText(license,"HereInk contributors OLD");
                using(File.Open(license,FileMode.Open,FileAccess.Read,FileShare.Read)) Rejected(folder,zip,Next);
                Rejected(folder,zip,Next,null,true);
                File.Delete(license);
                bool started=false;
                UpdateInstaller.Install(folder,Old,zip,Next,Hash(zip),delegate { started=true; });
                Check(started && Hash(File.ReadAllBytes(Path.Combine(folder,Names[0])))==Hash(newer),"Executable installed");
                for(int i=1;i<Names.Length;i++) Check(File.ReadAllText(Path.Combine(folder,Names[i])).EndsWith("NEW"),Names[i]);
                string[] old=Directory.GetFiles(folder,".HereInk-*.old");
                Check(old.Length==1 && Hash(File.ReadAllBytes(old[0]))==Hash(older),"Only previous image remains during handoff");
                Console.WriteLine("PASS {0} installer checks.",count);
                return 0;
            }
            catch(Exception e) { Console.Error.WriteLine(e); return 1; }
            finally {
                foreach(var path in Directory.GetFiles(folder)) File.Delete(path);
                Directory.Delete(folder);
            }
        }
    }
}
