using System.Buffers.Binary;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;

namespace Lacr;

internal static class SetupIdentity
{
    // The signed release manifest pins the hash of the entire installer, including
    // its certificate table. Also require exactly one Authenticode signer from our
    // pinned developer certificate. Do not modify the Windows trust store.
    internal static void Check(FileStream stream)
    {
        try
        {
            stream.Position=0;
            using var image=new PEReader(stream,PEStreamOptions.LeaveOpen);
            var cert=image.PEHeaders.PEHeader?.CertificateTableDirectory??throw new InvalidDataException();
            long offset=cert.RelativeVirtualAddress;
            if(offset<64||offset%8!=0||cert.Size is <16 or >1048576||offset+cert.Size!=stream.Length)
                throw new InvalidDataException();
            stream.Position=offset;
            Span<byte> header=stackalloc byte[8];stream.ReadExactly(header);
            int size=BinaryPrimitives.ReadInt32LittleEndian(header);
            if(size<16||size>cert.Size||cert.Size-size>7||
               BinaryPrimitives.ReadUInt16LittleEndian(header[4..])!=0x200||
               BinaryPrimitives.ReadUInt16LittleEndian(header[6..])!=2)throw new InvalidDataException();
            var data=new byte[size-8];stream.ReadExactly(data);
            var cms=new SignedCms();cms.Decode(data);
            if(cms.ContentInfo.ContentType.Value!="1.3.6.1.4.1.311.2.1.4"||cms.SignerInfos.Count!=1||
               cms.SignerInfos[0].Certificate?.GetCertHashString(HashAlgorithmName.SHA256)!=ReleaseIdentity.CertificateSHA256)
                throw new InvalidDataException();
            cms.CheckSignature(verifySignatureOnly:true);
        }
        catch(BadImageFormatException ex){throw new InvalidDataException("安装包格式不正确。",ex);}
    }
}
