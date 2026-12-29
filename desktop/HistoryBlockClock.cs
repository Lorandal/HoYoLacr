using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace Lacr;

// Chromium's blockfile cache reuses free slots. A later byte offset does not
// necessarily indicate a later visit. Read only block metadata, in memory,
// beside the game's verified cache. Unknown or changing formats have no vote.
// Layout: chromium/net/disk_cache/blockfile/{disk_format_base,disk_format,addr}.h
internal sealed class HistoryBlockClock
{
    private const int Header=8192, Map=80, Entry=256, Block=1024, Max=(Header-Map)*8;
    private const long EpochOffset=11644473600000L;
    private readonly Dictionary<int,(int Length,long Created)> clocks=new();
    private readonly byte[] live;
    private readonly int slots;
    private HistoryBlockClock(byte[] header,int slots) => (live,this.slots)=(header,slots);
    private static int Number(ReadOnlySpan<byte> bytes,int offset)=>
        BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]);
    private static bool Used(byte[] header,int n)=>(header[Map+n/8]&(1<<(n%8)))!=0;
    private static int ReadHeader(FileStream file,byte[] header,int id,int size)
    {
        if(file.Length<Header)return 0;
        file.ReadExactly(header);
        if(Number(header,0)!=unchecked((int)0xc104cac3)||Number(header,4)!=0x20000)return 0;
        int count=Number(header,20);
        if(BinaryPrimitives.ReadInt16LittleEndian(header.AsSpan(8))!=id||Number(header,12)!=size||
            Number(header,56)!=0||count is <=0 or >Max||file.Length<Header+(long)count*size)
            throw new HistoryIssue("pageBusy");
        return count;
    }

    internal static HistoryBlockClock? Read(FileStream pages,CancellationToken ct)
    {
        var header=new byte[Header];
        try
        {
            int blocks=ReadHeader(pages,header,2,Block);
            if(blocks==0)return null;
            var clock=new HistoryBlockClock(header,blocks);
            var metadata=new FileInfo(Path.Combine(Path.GetDirectoryName(pages.Name)!,"data_1"));
            if(!metadata.Exists||metadata.Attributes.HasFlag(FileAttributes.ReparsePoint))return clock;
            using var file=new FileStream(metadata.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,
                4096,FileOptions.SequentialScan);
            if(!WindowsTrust.SamePath(file))return clock;
            var entries=new byte[Header];
            int total=ReadHeader(file,entries,1,Entry);
            if(total==0)return clock;
            long upper=DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds();
            var buffer=new byte[64*1024];
            try
            {
                for(int index=0;index<total;index+=buffer.Length/Entry)
                {
                    ct.ThrowIfCancellationRequested();
                    int count=Math.Min(total-index,buffer.Length/Entry);
                    file.ReadExactly(buffer,0,count*Entry);
                    for(int i=0;i<count;i++)
                    {
                        if(!Used(entries,index+i))continue;
                        var item=buffer.AsSpan(i*Entry,40);
                        int address=Number(item,36),length=Number(item,32);
                        if(Number(item,20)!=0||((uint)address&0xfcff0000)!=0xb0020000)continue;
                        int slot=address&0xffff,span=((address>>24)&3)+1;
                        if(slot+span>blocks||length<=0||length>span*Block||length<=(span-1)*Block)continue;
                        long time=BinaryPrimitives.ReadInt64LittleEndian(item[24..])/1000-EpochOffset;
                        if(time<=0||time>upper)continue;
                        if(!clock.clocks.TryAdd(slot,(length,time)))clock.clocks[slot]=default;
                    }
                }
                return clock;
            }
            finally{CryptographicOperations.ZeroMemory(buffer);}
        }
        finally{pages.Position=0;}
    }

    // The key can have a short cache partition prefix. Correlate only URLs
    // ending exactly at the entry boundary, never an arbitrary embedded string.
    internal bool Match(long position,int length,out long? created)
    {
        created=null;
        if(position<Header)return false;
        int slot=(int)((position-Header)/Block),prefix=(int)((position-Header)%Block);
        if(slot>=slots||!Used(live,slot))return false;
        if(!clocks.TryGetValue(slot,out var entry))return true;
        if(entry.Length!=length+prefix||prefix>192)return false;
        for(int i=1;i*Block<entry.Length;i++)if(!Used(live,slot+i))return false;
        created=entry.Created;
        return true;
    }
}
