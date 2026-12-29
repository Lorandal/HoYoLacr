using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lacr;

internal static class PlanetArchive
{
    private const int MaxRows=150000, MaxPools=4096;
    private const int Integer=1, Text=3, Null=5;
    private const int Row=100, Done=101;
    private const uint ReadOnlyImage=4, NoVirtualTables=4;
    private static readonly UTF8Encoding Utf8=new(false,true);

    // The picker supplies a single closed Lotus archive. Never pass a source
    // path to SQLite, open sidecars or yield a preview before validating EOF.
    internal static IEnumerable<(string Uid,string Activity,string Cursor,string Item,string Slot,string DrawTime)>
        Read(byte[] data,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(data is not {Length:>=512 and <=48*1024*1024})throw new InvalidDataException();
        var image=data.ToArray();
        try
        {
            if(!image.AsSpan(0,16).SequenceEqual("SQLite format 3\0"u8)||image[18]!=1||image[19]!=1)
                throw new InvalidDataException();
            int page=BinaryPrimitives.ReadUInt16BigEndian(image.AsSpan(16));
            if(page==1)page=65536;
            if(page<512||(page&(page-1))!=0||image.Length%page!=0||
                BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(28))!=image.Length/page)
                throw new InvalidDataException();
            return ReadImage(image,ct);
        }
        catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
            or JsonException or DecoderFallbackException or CryptographicException or OverflowException)
        {
            throw new InvalidDataException();
        }
        finally{CryptographicOperations.ZeroMemory(image);}
    }

    private static List<(string,string,string,string,string,string)> ReadImage(byte[] image,CancellationToken ct)
    {
        var pin=GCHandle.Alloc(image,GCHandleType.Pinned);
        nint db=0;
        int budget=10000;
        Progress progress=_=>ct.IsCancellationRequested||--budget<=0?1:0;
        try
        {
            // READONLY | NOMUTEX | PRIVATECACHE. This handle stays on the calling thread.
            Check(sqlite3_open_v2(":memory:",out db,0x48001,0));
            Check(sqlite3_deserialize(db,"main",pin.AddrOfPinnedObject(),image.Length,image.Length,ReadOnlyImage));
            // Triggers, extension loading, views and trusted-schema features stay off.
            foreach(int op in new[]{1003,1005,1015,1017})Check(sqlite3_db_config(db,op,0,0));
            Check(sqlite3_db_config(db,1010,1,0)); // SQLITE_DBCONFIG_DEFENSIVE
            sqlite3_limit(db,0,8*1024*1024); // row / value bytes
            sqlite3_limit(db,1,4096);       // SQL bytes
            sqlite3_limit(db,2,32);         // columns
            sqlite3_limit(db,3,16);         // expression depth
            sqlite3_limit(db,7,0);          // attached databases
            Check(sqlite3_set_authorizer(db,ReadOnly,0));
            sqlite3_progress_handler(db,1000,progress,0);
            void Select(string sql,Action<nint> visit)
            {
                ct.ThrowIfCancellationRequested();
                int rc=sqlite3_prepare_v3(db,sql,-1,NoVirtualTables,out var stmt,0);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    Check(rc);
                    if(stmt==0||sqlite3_stmt_readonly(stmt)!=1)throw new InvalidDataException();
                    while((rc=sqlite3_step(stmt))==Row)
                    {
                        ct.ThrowIfCancellationRequested();
                        visit(stmt);
                    }
                    ct.ThrowIfCancellationRequested();
                    if(rc!=Done)throw new InvalidDataException();
                }
                finally{if(stmt!=0)sqlite3_finalize(stmt);}
            }
            CheckSchema(Select);
            string? subject=null,uid=null;
            Select("SELECT subject,identity FROM main.bindings NOT INDEXED LIMIT 2",s=>{
                if(subject!=null)throw new InvalidDataException();
                subject=StringAt(s,0,64);
                uid=Identity(s,subject);
            });
            if(uid==null)throw new InvalidDataException();
            bool snapshot=false;
            Select("SELECT subject FROM main.snapshots NOT INDEXED LIMIT 2",s=>{
                if(snapshot||StringAt(s,0,64)!=subject)throw new InvalidDataException();
                snapshot=true;
            });
            if(!snapshot)throw new InvalidDataException();
            var activities=new HashSet<long>();
            Select("SELECT subject,activity FROM main.pools NOT INDEXED",s=>{
                if(activities.Count>=MaxPools||StringAt(s,0,64)!=subject||!activities.Add(Activity(s)))
                    throw new InvalidDataException();
            });
            var seen=new HashSet<(long,string)>();
            var rows=new List<(string,string,string,string,string,string)>();
            Select("SELECT subject,activity,cursor,item,slot,draw_time FROM main.records NOT INDEXED",s=>{
                if(rows.Count>=MaxRows||StringAt(s,0,64)!=subject)throw new InvalidDataException();
                long activity=Activity(s);
                string cursor=Digits(s,2,30),item=Digits(s,3,10),slot=Digits(s,4,10),time=StringAt(s,5,19);
                if(!activities.Contains(activity)||!seen.Add((activity,cursor))||
                    !DateTime.TryParseExact(time,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))
                    throw new InvalidDataException();
                rows.Add((uid,activity.ToString(CultureInfo.InvariantCulture),cursor,item,slot,time));
            });
            if(rows.Count==0)throw new InvalidDataException();
            return rows;
        }
        finally
        {
            if(db!=0)sqlite3_close_v2(db);
            GC.KeepAlive(progress);
            pin.Free();
        }
    }

    // Compare the on-disk format only. SQL in the schema is never executed as
    // a statement. Each expected primary key has exactly one automatic index.
    private static void CheckSchema(Action<string,Action<nint>> select)
    {
        var layout=new Dictionary<string,string>{
            ["bindings"]="bindingtextprimarykey,subjecttextnotnull,identitytextnotnull",
            ["snapshots"]="subjecttextprimarykey,catalogtextnotnull,updated_atintegernotnull",
            ["pools"]="subjecttextnotnull,activityintegernotnull,poolinteger,catalogtextnotnull,primarykey(subject,activity)",
            ["records"]="subjecttextnotnull,activityintegernotnull,cursortextnotnull,itemtextnotnull,slottextnotnull,draw_timetextnotnull,primarykey(subject,activity,cursor)"
        };
        var objects=new HashSet<string>();
        var pages=new HashSet<long>();
        select("SELECT type,name,tbl_name,rootpage,sql FROM main.sqlite_master LIMIT 9",s=>{
            string type=StringAt(s,0,8),name=StringAt(s,1,64),table=StringAt(s,2,32);
            var page=sqlite3_column_int64(s,3);
            if(!layout.TryGetValue(table,out var columns)||!objects.Add(name)||page<2||!pages.Add(page))
                throw new InvalidDataException();
            if(type=="index"&&name=="sqlite_autoindex_"+table+"_1"&&sqlite3_column_type(s,4)==Null)return;
            if(type!="table"||name!=table)throw new InvalidDataException();
            string ddl=StringAt(s,4,1024);
            string compact=string.Concat(ddl.Where(c=>!char.IsWhiteSpace(c))).ToLowerInvariant();
            if(compact!="createtable"+table+"("+columns+")")throw new InvalidDataException();
        });
        if(objects.Count!=layout.Count*2)throw new InvalidDataException();
    }

    private static string Identity(nint stmt,string subject)
    {
        var pointer=Value(stmt,1,4096,out int count);
        Span<byte> canonical=stackalloc byte[80];
        byte[] json=new byte[count];
        try
        {
            Marshal.Copy(pointer,json,0,count);
            var reader=new Utf8JsonReader(json,new JsonReaderOptions{MaxDepth=4});
            if(!reader.Read()||reader.TokenType!=JsonTokenType.StartObject)throw new InvalidDataException();
            string? uid=null;
            bool region=false;
            int size=0;
            while(reader.Read()&&reader.TokenType!=JsonTokenType.EndObject)
            {
                if(reader.TokenType!=JsonTokenType.PropertyName)throw new InvalidDataException();
                bool user=reader.ValueTextEquals("uid"u8),server=reader.ValueTextEquals("region"u8),owner=reader.ValueTextEquals("accountId"u8);
                if(!reader.Read())throw new InvalidDataException();
                if(!user&&!server&&!owner){reader.Skip();continue;}
                if(reader.TokenType!=JsonTokenType.String)throw new InvalidDataException();
                if(server)
                {
                    if(region||!reader.ValueTextEquals("prod_gf_cn"u8))throw new InvalidDataException();
                    region=true;
                    continue;
                }
                var value=reader.ValueSpan;
                if(value.Length is <1 or >20||value[0]=='0'||value.ContainsAnyExceptInRange((byte)'0',(byte)'9'))
                    throw new InvalidDataException();
                if(user)
                {
                    if(uid!=null||value.Length is <6 or >11)throw new InvalidDataException();
                    uid=Utf8.GetString(value);
                }
                else
                {
                    if(size!=0)throw new InvalidDataException();
                    "[\""u8.CopyTo(canonical);
                    value.CopyTo(canonical[2..]);
                    size=2+value.Length;
                }
            }
            if(uid==null||!region||size==0||reader.TokenType!=JsonTokenType.EndObject||reader.Read())
                throw new InvalidDataException();
            // Lotus scopes the subject to the same account, UID and region.
            // Never materialize account metadata as strings or read QQ keys.
            size+=Utf8.GetBytes("\",\""+uid+"\",\"prod_gf_cn\"]",canonical[size..]);
            if(Convert.ToHexStringLower(SHA256.HashData(canonical[..size]))!=subject)throw new InvalidDataException();
            return uid;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(json);
            CryptographicOperations.ZeroMemory(canonical);
        }
    }

    private static long Activity(nint stmt)
    {
        if(sqlite3_column_type(stmt,1)!=Integer)throw new InvalidDataException();
        long n=sqlite3_column_int64(stmt,1);
        return n is >0 and <=int.MaxValue?n:throw new InvalidDataException();
    }
    private static string Digits(nint stmt,int column,int max)
    {
        var value=StringAt(stmt,column,max);
        return value.All(char.IsAsciiDigit)?value:throw new InvalidDataException();
    }
    private static nint Value(nint stmt,int column,int max,out int length)
    {
        if(sqlite3_column_type(stmt,column)!=Text)throw new InvalidDataException();
        var address=sqlite3_column_text(stmt,column);
        length=sqlite3_column_bytes(stmt,column);
        if(address==0||length<=0||length>max)throw new InvalidDataException();
        return address;
    }
    private static string StringAt(nint stmt,int column,int max)
    {
        var address=Value(stmt,column,max,out int length);
        return Marshal.PtrToStringUTF8(address,length)??throw new InvalidDataException();
    }
    private static void Check(int result)
    {
        if(result!=0)throw new InvalidDataException();
    }

    private const string Library="winsqlite3.dll";
    private const DllImportSearchPath SystemOnly=DllImportSearchPath.System32;
    private delegate int Authorizer(nint state,int op,nint first,nint second,nint database,nint source);
    private delegate int Progress(nint state);
    private static readonly Authorizer ReadOnly=(_,op,_,_,_,_)=>op is 20 or 21?0:1; // READ and SELECT only
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern int sqlite3_open_v2(string name,out nint db,int flags,nint vfs);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern int sqlite3_deserialize(nint db,string schema,nint image,long size,long capacity,uint flags);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern int sqlite3_db_config(nint db,int option,int value,nint result);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern int sqlite3_limit(nint db,int index,int limit);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern int sqlite3_set_authorizer(nint db,Authorizer callback,nint state);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern void sqlite3_progress_handler(nint db,int steps,Progress callback,nint state);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern int sqlite3_prepare_v3(nint db,string sql,int bytes,uint flags,out nint stmt,nint tail);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern int sqlite3_stmt_readonly(nint stmt);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern int sqlite3_step(nint stmt);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern int sqlite3_column_type(nint stmt,int column);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern long sqlite3_column_int64(nint stmt,int column);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern nint sqlite3_column_text(nint stmt,int column);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern int sqlite3_column_bytes(nint stmt,int column);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern int sqlite3_finalize(nint stmt);
    [DefaultDllImportSearchPaths(SystemOnly),DllImport(Library)] private static extern int sqlite3_close_v2(nint db);
}
