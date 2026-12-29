namespace Lacr;

internal static class WallpaperVideo
{
    private readonly record struct Element(uint Id, int Offset, int Body, int End)
    {
        internal ReadOnlySpan<byte> Data(byte[] buffer) => buffer.AsSpan(Body, End - Body);
        internal void Discard(byte[] buffer)
        {
            // EBML Void keeps cue and seek offsets valid.
            int width = Body - Offset - 1;
            if (width is < 1 or > 8) throw new System.IO.InvalidDataException();
            ulong size = (1UL << (width * 7)) | (uint)(End - Body);
            buffer[Offset] = 0xec;
            for (int i = Body - 1; i > Offset; i--) { buffer[i] = (byte)size; size >>= 8; }
            buffer.AsSpan(Body, End - Body).Clear();
        }
    }

    private static ulong Read(byte[] bytes, ref int position, int end, bool id = false)
    {
        if (position >= end || bytes[position] == 0) throw new System.IO.InvalidDataException();
        int marker = 128, n = 1;
        while ((bytes[position] & marker) == 0) { marker >>= 1; n++; }
        if (n > (id ? 4 : 8) || position + n > end) throw new System.IO.InvalidDataException();
        ulong result = (uint)(bytes[position++] & (id ? 255 : marker - 1));
        for (int i = 1; i < n; i++) result = (result << 8) | bytes[position++];
        return !id && result == (1UL << (7 * n)) - 1 ? ulong.MaxValue : result;
    }

    private static IEnumerable<Element> Children(byte[] bytes, int start, int end)
    {
        for (int i = start; i < end;)
        {
            int begin = i;
            uint id = (uint)Read(bytes, ref i, end, true);
            ulong length = Read(bytes, ref i, end);
            if (length == ulong.MaxValue && id == 0x18538067) length = (uint)(end - i);
            if (length > (ulong)(end - i)) throw new System.IO.InvalidDataException();
            int next = i + (int)length;
            yield return new Element(id, begin, i, next);
            i = next;
        }
    }

    internal static void KeepPicture(byte[] bytes)
    {
        if (bytes.Length < 64 || !bytes.AsSpan(0, 4).SequenceEqual(new byte[]{0x1a,0x45,0xdf,0xa3}))
            throw new System.IO.InvalidDataException();
        var segment = Children(bytes, 0, bytes.Length).FirstOrDefault(e => e.Id == 0x18538067);
        var tracks = Children(bytes, segment.Body, segment.End).Single(e => e.Id == 0x1654ae6b);
        int video = 0;
        foreach (var entry in Children(bytes, tracks.Body, tracks.End))
        {
            if (entry.Id == 0xbf) entry.Discard(bytes);
            if (entry.Id != 0xae) continue;
            int type = 0, number = 0;
            bool supported = false;
            foreach (var field in Children(bytes, entry.Body, entry.End))
            {
                var data = field.Data(bytes);
                if (field.Id == 0x83 && data.Length == 1) type = data[0];
                if (field.Id == 0xd7 && data.Length == 1) number = data[0];
                if (field.Id == 0x86) supported = data.SequenceEqual("V_VP9"u8) ||
                    data.SequenceEqual("V_VP8"u8) || data.SequenceEqual("V_AV1"u8);
            }
            if (type == 2) entry.Discard(bytes);
            else if (type == 1 && supported && number > 0 && video == 0) video = number;
            else throw new System.IO.InvalidDataException();
        }
        if (video == 0 || !PublicContent.OnlyVideo(bytes.AsSpan(0, tracks.End))) throw new System.IO.InvalidDataException();
        bool frames = false;
        foreach (var part in Children(bytes, segment.Body, segment.End))
        {
            if (part.Id == 0xbf) part.Discard(bytes);
            if (part.Id != 0x1f43b675) continue;
            foreach (var block in Children(bytes, part.Body, part.End))
            {
                if (block.Id == 0xbf) block.Discard(bytes);
                if (block.Id is not (0xa3 or 0xa0)) continue;
                var packet = block.Id == 0xa3 ? block : Children(bytes, block.Body, block.End).Single(f => f.Id == 0xa1);
                int pos = packet.Body;
                if (Read(bytes, ref pos, packet.End) != (ulong)video) block.Discard(bytes);
                else frames = true;
            }
        }
        if (!frames) throw new System.IO.InvalidDataException();
    }
}
