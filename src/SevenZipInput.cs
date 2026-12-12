using System;
using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KeySkin
{
    // Windows' built-in libarchive, only for inputs with a 7z signature. Convert to
    // a seekable private ZIP stream; no path from the input is ever written to disk.
    internal static class SevenZipInput
    {
        const string Lib="archiveint.dll";
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern IntPtr archive_read_new();
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int archive_read_support_format_7zip(IntPtr a);
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Unicode,ExactSpelling=true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int archive_read_open_filename_w(IntPtr a,string path,UIntPtr block);
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int archive_read_next_header(IntPtr a,out IntPtr entry);
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern long archive_entry_size(IntPtr e);
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern IntPtr archive_entry_pathname_w(IntPtr e);
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern uint archive_entry_filetype(IntPtr e);
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern IntPtr archive_read_data(IntPtr a,[Out]byte[] buf,UIntPtr size);
        [DllImport(Lib,CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int archive_read_free(IntPtr a);
        public static Stream Open(string path)
        {
            var input=File.OpenRead(path);
            var sig=new byte[6];int n=input.Read(sig,0,6);input.Position=0;
            if(n!=6||sig[0]!=0x37||sig[1]!=0x7a||sig[2]!=0xbc||sig[3]!=0xaf||sig[4]!=0x27||sig[5]!=0x1c) return input;
            input.Dispose();
            try { return Convert(path); }
            catch(Exception e) when(e is DllNotFoundException || e is EntryPointNotFoundException)
            { return ConvertWithTar(path,e); }
        }
        static FileStream TemporaryZip() =>
            new FileStream(Path.Combine(Path.GetTempPath(),"keyskin-"+Guid.NewGuid().ToString("N")+".tmp"),
                FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose);

        static Stream ConvertWithTar(string path,Exception originalError)
        {
            // Older Windows builds ship bsdtar without a public libarchive DLL.
            // Stream a ZIP to stdout. bsdtar never extracts archive paths to disk.
            string tar=Path.Combine(Environment.SystemDirectory,"tar.exe");
            if(!File.Exists(tar))
                throw new InvalidDataException("此 Windows 没有可用的 7z 解码器。可以将原文件重新压成 ZIP，或选择已解包的皮肤目录。",originalError);
            string source=Path.GetFullPath(path);
            var settings=new ProcessStartInfo(tar,"-c --format=zip --options=zip:hdrcharset=UTF-8 -f - \"@"+source+"\"") {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true
            };
            var temp=TemporaryZip();
            try
            {
                using(var process=Process.Start(settings))
                {
                    var errors=process.StandardError.ReadToEndAsync();
                    try { process.StandardOutput.BaseStream.CopyTo(temp); }
                    catch(IOException)
                    {
                        if(!process.HasExited)
                        {
                            try { process.Kill(); } catch(InvalidOperationException) { }
                        }
                        throw;
                    }
                    process.WaitForExit();
                    string detail=errors.GetAwaiter().GetResult().Trim();
                    if(process.ExitCode!=0)
                        throw new InvalidDataException("Windows tar 无法读取 7z 皮肤包："+detail);
                }
                temp.Position=0;
                return temp;
            }
            catch { temp.Dispose();throw; }
        }
        static Stream Convert(string path)
        {
            IntPtr a=archive_read_new();if(a==IntPtr.Zero) throw new InvalidDataException("无法创建 7z 读取器。");
            FileStream temp=null;
            try
            {
                if(archive_read_support_format_7zip(a)!=0 || archive_read_open_filename_w(a,path,(UIntPtr)65536)!=0)
                    throw new InvalidDataException("无法读取 7z 皮肤包。");
                temp=TemporaryZip();
                using(var dest=new ZipArchive(temp,ZipArchiveMode.Create,true))
                {
                    int count=0;var buf=new byte[65536];
                    var disk=new DriveInfo(Path.GetPathRoot(temp.Name));
                    for(;;)
                    {
                        int code=archive_read_next_header(a,out var item);if(code==1) break;
                        if(code!=0 || item==IntPtr.Zero) throw new InvalidDataException("7z 目录损坏或已加密。");
                        if(++count>24000) throw new InvalidDataException("皮肤包含的文件过多。");
                        if(archive_entry_filetype(item)!=0x8000) continue;
                        string name=Marshal.PtrToStringUni(archive_entry_pathname_w(item));
                        if(string.IsNullOrEmpty(name)) throw new InvalidDataException("7z 文件名无法读取。");
                        name=Archive.Resolve("",name);
                        long size=archive_entry_size(item);
                        if(size<0) throw new InvalidDataException("7z 文件大小无效："+name);
                        if(size>disk.AvailableFreeSpace) throw new IOException("临时目录空间不足以展开 7z 文件："+name);
                        using(var s=dest.CreateEntry(name,CompressionLevel.NoCompression).Open())
                        {
                            long wrote=0;
                            for(;;)
                            {
                                long got=archive_read_data(a,buf,(UIntPtr)buf.Length).ToInt64();
                                if(got==0) break;
                                if(got<0 || got>buf.Length || (wrote+=got)>size) throw new InvalidDataException("7z 文件损坏或已加密："+name);
                                s.Write(buf,0,(int)got);
                            }
                            if(wrote!=size) throw new InvalidDataException("不完整的 7z 文件："+name);
                        }
                    }
                }
                temp.Position=0;return temp;
            }
            catch { temp?.Dispose();throw; }
            finally { archive_read_free(a); }
        }
    }
}
