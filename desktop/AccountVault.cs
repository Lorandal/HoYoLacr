using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace Lacr;

internal sealed class AccountVault(string root) : IAccountVault
{
    private const string DataFile="mys-account.dat",ForgetFile="mys-account.forget";
    private const int Version=1,Header=sizeof(int)+sizeof(long),MaxData=64*1024,MaxFile=128*1024;
    private static readonly byte[] Purpose="Lacr.Account"u8.ToArray();
    private static readonly object Gate=new();
    private bool revoked;

    private string? Local(string name)=>root is {Length:>=3}&&char.IsAsciiLetter(root[0])&&
        root[1]==':'&&root[2]=='\\'&&Path.GetFullPath(root)==root?CommunityFiles.Local(root,name):null;

    public byte[]? Read()
    {
        lock(Gate)
        {
            try
            {
                if(Local(DataFile) is not string path||Local(ForgetFile) is not string marker)return null;
                if(File.Exists(marker)){Forget();return null;}
                if(revoked||!File.Exists(path))return null;
                byte[] encrypted;
                using(var input=RegisteredInstallations.OpenFile(path,MaxFile))
                {
                    encrypted=new byte[input.Length];
                    input.ReadExactly(encrypted);
                }
                byte[] frame=ProtectedData.Unprotect(encrypted,Purpose,DataProtectionScope.CurrentUser);
                try
                {
                    if(frame.Length is <=Header or >Header+MaxData||
                        BinaryPrimitives.ReadInt32LittleEndian(frame)!=Version)throw new InvalidDataException();
                    long issued=BinaryPrimitives.ReadInt64LittleEndian(frame.AsSpan(sizeof(int)));
                    long now=DateTime.UtcNow.Ticks;
                    if(issued>now||issued<=now-30*TimeSpan.TicksPerDay)throw new InvalidDataException();
                    // Do not return the decrypted frame. The caller owns and wipes its copy.
                    return frame.AsSpan(Header).ToArray();
                }
                finally{CryptographicOperations.ZeroMemory(frame);}
            }
            catch(Exception ex)when(InstallPolicy.SafeFailure(ex))
            {
                if(ex is InvalidDataException or CryptographicException)Forget();
                return null;
            }
        }
    }

    public bool Save(byte[] data)
    {
        lock(Gate)
        {
            try
            {
                if(data is not {Length:>0 and <=MaxData})throw new InvalidDataException();
                if(Local(DataFile) is not string path||Local(ForgetFile) is not string marker)return false;
                byte[] frame=new byte[Header+data.Length],encrypted;
                try
                {
                    BinaryPrimitives.WriteInt32LittleEndian(frame,Version);
                    BinaryPrimitives.WriteInt64LittleEndian(frame.AsSpan(sizeof(int)),DateTime.UtcNow.Ticks);
                    data.CopyTo(frame,Header);
                    encrypted=ProtectedData.Protect(frame,Purpose,DataProtectionScope.CurrentUser);
                }
                finally{CryptographicOperations.ZeroMemory(frame);}
                if(encrypted.Length>MaxFile||Local(DataFile)!=path)throw new InvalidDataException();
                ComponentFile.Write(path,encrypted,true);
                if(Local(ForgetFile)!=marker)throw new InvalidDataException();
                File.Delete(marker);
                revoked=false;
                return true;
            }
            catch(Exception ex)when(InstallPolicy.SafeFailure(ex))
            {
                Forget();
                return false;
            }
        }
    }

    public void Clear(){lock(Gate)Forget();}

    private void Forget()
    {
        revoked=true;
        try
        {
            if(Local(DataFile) is not string path)return;
            try{File.Delete(path);}
            catch(Exception ex)when(InstallPolicy.SafeFailure(ex))
            {
                // Locked during logout or replacement. Revoke across a restart, then retry deletion.
                if(Local(ForgetFile) is string marker&&!File.Exists(marker))ComponentFile.Write(marker,[],false);
                return;
            }
            if(Local(ForgetFile) is string pending)File.Delete(pending);
            revoked=false;
        }
        catch(Exception ex)when(InstallPolicy.SafeFailure(ex)){}
    }
}
