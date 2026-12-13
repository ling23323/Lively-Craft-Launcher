using System.IO;
using System.IO.Compression;
using System.Text;

namespace LivelyCraft.Services;

/// <summary>轻量 NBT 读写：用于读写存档 level.dat（gzip 压缩的 NBT）。</summary>
public sealed class NbtTag
{
    public const byte TagEnd = 0, TagByte = 1, TagShort = 2, TagInt = 3, TagLong = 4,
        TagFloat = 5, TagDouble = 6, TagByteArray = 7, TagString = 8, TagList = 9,
        TagCompound = 10, TagIntArray = 11, TagLongArray = 12;

    public required byte Type { get; init; }
    public string Name { get; set; } = "";
    public object? Value { get; set; }

    public NbtTag? Child(string name) =>
        Value is List<NbtTag> children ? children.FirstOrDefault(t => t.Name == name) : null;

    public static NbtTag Compound(string name = "") => new() { Type = TagCompound, Name = name, Value = new List<NbtTag>() };
    public static NbtTag ListTag(string name, byte itemType, List<NbtTag> items) => new() { Type = TagList, Name = name, Value = (itemType, items) };
}

public static class NbtFile
{
    public static NbtTag ReadGzip(string path)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new BinaryReader(gzip, Encoding.UTF8, leaveOpen: true);
        var tag = ReadTag(reader, readName: true);
        if (tag is null) throw new InvalidDataException("level.dat 不是有效的 NBT。");
        return tag;
    }

    public static void WriteGzip(string path, NbtTag root)
    {
        var tmp = path + ".tmp";
        using (var file = File.Create(tmp))
        using (var gzip = new GZipStream(file, CompressionMode.Compress))
        using (var writer = new BinaryWriter(gzip, Encoding.UTF8, leaveOpen: true))
        {
            WriteTag(writer, root);
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static NbtTag? ReadTag(BinaryReader reader, bool readName)
    {
        var type = reader.ReadByte();
        if (type == NbtTag.TagEnd) return null;
        var name = readName ? ReadString(reader) : "";
        var tag = new NbtTag { Type = type, Name = name };
        tag.Value = type switch
        {
            NbtTag.TagByte => reader.ReadByte(),
            NbtTag.TagShort => reader.ReadInt16(),
            NbtTag.TagInt => reader.ReadInt32(),
            NbtTag.TagLong => reader.ReadInt64(),
            NbtTag.TagFloat => reader.ReadSingle(),
            NbtTag.TagDouble => reader.ReadDouble(),
            NbtTag.TagByteArray => ReadByteArray(reader),
            NbtTag.TagString => ReadString(reader),
            NbtTag.TagList => ReadList(reader),
            NbtTag.TagCompound => ReadCompound(reader),
            NbtTag.TagIntArray => ReadIntArray(reader),
            NbtTag.TagLongArray => ReadLongArray(reader),
            _ => throw new InvalidDataException("未知 NBT 标签类型：" + type),
        };
        return tag;
    }

    private static string ReadString(BinaryReader reader)
    {
        var length = reader.ReadUInt16();
        return length == 0 ? "" : Encoding.UTF8.GetString(reader.ReadBytes(length));
    }

    private static List<NbtTag> ReadCompound(BinaryReader reader)
    {
        var children = new List<NbtTag>();
        while (true)
        {
            var child = ReadTag(reader, readName: true);
            if (child is null) break;
            children.Add(child);
        }
        return children;
    }

    private static object ReadList(BinaryReader reader)
    {
        var itemType = reader.ReadByte();
        var count = ReadArrayLength(reader);
        var items = new List<NbtTag>(Math.Min(count, 4096));
        for (var i = 0; i < count; i++)
        {
            items.Add(new NbtTag
            {
                Type = itemType,
                Name = "",
                Value = ReadPayload(reader, itemType),
            });
        }
        return (itemType, items);
    }

    private static object? ReadPayload(BinaryReader reader, byte type) => type switch
    {
        NbtTag.TagByte => reader.ReadByte(),
        NbtTag.TagShort => reader.ReadInt16(),
        NbtTag.TagInt => reader.ReadInt32(),
        NbtTag.TagLong => reader.ReadInt64(),
        NbtTag.TagFloat => reader.ReadSingle(),
        NbtTag.TagDouble => reader.ReadDouble(),
        NbtTag.TagByteArray => ReadByteArray(reader),
        NbtTag.TagString => ReadString(reader),
        NbtTag.TagList => ReadList(reader),
        NbtTag.TagCompound => ReadCompound(reader),
        NbtTag.TagIntArray => ReadIntArray(reader),
        NbtTag.TagLongArray => ReadLongArray(reader),
        _ => throw new InvalidDataException("未知 NBT 列表项类型：" + type),
    };

    /// <summary>
    /// 数组 / 列表长度上限（元素数）。GZipStream 不可 Seek，无法用剩余字节数校验，
    /// 这里用固定上限挡住「损坏 / 恶意文件用一个长度字段申请几百 MB 内存」的情况。
    /// </summary>
    private const int MaxArrayLength = 16 * 1024 * 1024;

    private static int ReadArrayLength(BinaryReader reader)
    {
        var length = reader.ReadInt32();
        if (length is < 0 or > MaxArrayLength)
        {
            throw new InvalidDataException($"NBT 数组长度非法（{length}），文件可能已损坏。");
        }
        return length;
    }

    private static byte[] ReadByteArray(BinaryReader reader)
    {
        var length = ReadArrayLength(reader);
        var bytes = reader.ReadBytes(length);
        // ReadBytes 在数据不足时返回短数组：视为文件截断，避免把半截数据当成有效标签。
        if (bytes.Length != length) throw new EndOfStreamException("NBT 字节数组数据不完整。");
        return bytes;
    }

    private static int[] ReadIntArray(BinaryReader reader)
    {
        var length = ReadArrayLength(reader);
        var values = new int[length];
        for (var i = 0; i < length; i++) values[i] = reader.ReadInt32();
        return values;
    }

    private static long[] ReadLongArray(BinaryReader reader)
    {
        var length = ReadArrayLength(reader);
        var values = new long[length];
        for (var i = 0; i < length; i++) values[i] = reader.ReadInt64();
        return values;
    }

    private static void WriteTag(BinaryWriter writer, NbtTag tag)
    {
        writer.Write(tag.Type);
        if (tag.Type == NbtTag.TagEnd) return;
        WriteString(writer, tag.Name);
        WritePayload(writer, tag.Type, tag.Value);
    }

    private static void WriteString(BinaryWriter writer, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        writer.Write((ushort)bytes.Length);
        writer.Write(bytes);
    }

    private static void WritePayload(BinaryWriter writer, byte type, object? value)
    {
        switch (type)
        {
            case NbtTag.TagByte: writer.Write((byte)value!); break;
            case NbtTag.TagShort: writer.Write((short)value!); break;
            case NbtTag.TagInt: writer.Write((int)value!); break;
            case NbtTag.TagLong: writer.Write((long)value!); break;
            case NbtTag.TagFloat: writer.Write((float)value!); break;
            case NbtTag.TagDouble: writer.Write((double)value!); break;
            case NbtTag.TagByteArray:
            {
                var bytes = (byte[])value!;
                writer.Write(bytes.Length);
                writer.Write(bytes);
                break;
            }
            case NbtTag.TagString: WriteString(writer, (string)value!); break;
            case NbtTag.TagList:
            {
                var (itemType, items) = ((byte, List<NbtTag>))value!;
                writer.Write(itemType);
                writer.Write(items.Count);
                foreach (var item in items) WritePayload(writer, itemType, item.Value);
                break;
            }
            case NbtTag.TagCompound:
            {
                foreach (var child in (List<NbtTag>)value!)
                {
                    writer.Write(child.Type);
                    WriteString(writer, child.Name);
                    WritePayload(writer, child.Type, child.Value);
                }
                writer.Write(NbtTag.TagEnd);
                break;
            }
            // 数组标签的格式是「int 长度 + 元素」，漏写长度会让存档 level.dat 整体错位，
            // 所以这里必须与 ReadIntArray / ReadLongArray 的读取顺序严格对称。
            case NbtTag.TagIntArray:
            {
                var values = (int[])value!;
                writer.Write(values.Length);
                foreach (var item in values) writer.Write(item);
                break;
            }
            case NbtTag.TagLongArray:
            {
                var values = (long[])value!;
                writer.Write(values.Length);
                foreach (var item in values) writer.Write(item);
                break;
            }
            default: throw new InvalidDataException("未知 NBT 标签类型：" + type);
        }
    }
}
