using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace ExileCore.Core.Localization;

/// <summary>One column of a game table: its type and the byte offset inside a row.</summary>
public sealed record DatColumn(string Name, string Type, bool Array, int Offset, int Size);

/// <summary>
/// Column layouts of the PoE 2 tables, from the community dat-schema (schema.min.json, MIT,
/// github.com/poe-tool-dev/dat-schema). Only tables valid for PoE 2 (validFor 2 or 3) are read.
/// </summary>
public sealed class DatSchema
{
    private readonly Dictionary<string, (List<DatColumn> Columns, int RowSize)> _tables = new(StringComparer.OrdinalIgnoreCase);
    public long CreatedAt { get; private init; }

    public static DatSchema Parse(byte[] json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var schema = new DatSchema { CreatedAt = root.TryGetProperty("createdAt", out var at) ? at.GetInt64() : 0 };
        var chosen = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in root.GetProperty("tables").EnumerateArray())
        {
            var valid = table.GetProperty("validFor").GetInt32();
            if (valid is not (2 or 3)) continue;
            var name = table.GetProperty("name").GetString()!;
            // A table defined both for PoE 2 and for both games uses the PoE 2 definition.
            if (!chosen.ContainsKey(name) || valid == 2) chosen[name] = table;
        }
        foreach (var (name, table) in chosen)
        {
            var columns = new List<DatColumn>();
            var offset = 0;
            foreach (var column in table.GetProperty("columns").EnumerateArray())
            {
                var type = column.GetProperty("type").GetString()!;
                var array = column.GetProperty("array").GetBoolean();
                var interval = column.TryGetProperty("interval", out var i) && i.GetBoolean();
                var size = array ? 16 : SizeOf(type) * (interval ? 2 : 1);
                var label = column.GetProperty("name").ValueKind == JsonValueKind.String ? column.GetProperty("name").GetString()! : "";
                if (label.Length > 0) columns.Add(new DatColumn(label, type, array, offset, size));
                offset += size;
            }
            schema._tables[name] = (columns, offset);
        }
        return schema;
    }

    private static int SizeOf(string type) => type switch
    {
        "bool" => 1,
        "i16" or "u16" => 2,
        "i32" or "u32" or "f32" or "enumrow" => 4,
        "i64" or "u64" or "f64" or "string" or "row" => 8,
        "foreignrow" => 16,
        "array" => 16,
        _ => throw new InvalidDataException("unknown column type in the table schema: " + type)
    };

    public (IReadOnlyList<DatColumn> Columns, int RowSize) Table(string name) =>
        _tables.TryGetValue(name, out var table) ? table : throw new InvalidDataException("the table schema has no PoE 2 table " + name);
}

/// <summary>
/// A .datc64 table: row count, fixed-size rows, then variable data that starts with eight 0xBB bytes. Strings are
/// UTF-16 and, like arrays, referenced by offsets into the variable section.
/// </summary>
public sealed class DatTable
{
    private const ulong Null = 0xFEFEFEFEFEFEFEFE;
    private readonly byte[] _data;
    private readonly int _variable;
    private readonly Dictionary<string, DatColumn> _columns;

    public string Name { get; }
    public int Rows { get; }
    public int RowLength { get; }
    /// <summary>Row length the schema expects; a different real length means the schema may be older than the client.</summary>
    public int SchemaRowLength { get; }

    private DatTable(string name, byte[] data, int rows, int rowLength, int variable, IReadOnlyList<DatColumn> columns, int schemaLength)
    {
        (Name, _data, Rows, RowLength, _variable, SchemaRowLength) = (name, data, rows, rowLength, variable, schemaLength);
        _columns = new Dictionary<string, DatColumn>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in columns) _columns.TryAdd(column.Name, column);
    }

    public static DatTable Read(string name, byte[] data, DatSchema schema)
    {
        var (columns, schemaLength) = schema.Table(name);
        if (data.Length < 12) throw new InvalidDataException(name + ": the table file is too short");
        var rows = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (rows < 0 || rows > 10_000_000) throw new InvalidDataException(name + ": impossible row count");
        ReadOnlySpan<byte> marker = [0xBB, 0xBB, 0xBB, 0xBB, 0xBB, 0xBB, 0xBB, 0xBB];
        var boundary = -1;
        for (var from = 4; from <= data.Length - 8;)
        {
            var found = data.AsSpan(from).IndexOf(marker);
            if (found < 0) break;
            var at = from + found;
            if (rows == 0 || (at - 4) % rows == 0) { boundary = at; break; }
            from = at + 1;
        }
        if (boundary < 0) throw new InvalidDataException(name + ": the variable data marker was not found");
        var rowLength = rows == 0 ? 0 : (boundary - 4) / rows;
        return new DatTable(name, data, rows, rowLength, boundary, columns, schemaLength);
    }

    public bool Has(string column) => _columns.TryGetValue(column, out var c) && c.Offset + c.Size <= RowLength;

    private ReadOnlySpan<byte> Field(int row, string column, bool array)
    {
        if (!_columns.TryGetValue(column, out var c)) throw new InvalidDataException($"{Name}: the schema has no column {column}");
        if (c.Array != array) throw new InvalidDataException($"{Name}.{column}: array/scalar mismatch");
        if ((uint)row >= (uint)Rows) throw new ArgumentOutOfRangeException(nameof(row));
        if (c.Offset + c.Size > RowLength) throw new InvalidDataException($"{Name}.{column}: outside the real row (schema out of date)");
        return _data.AsSpan(4 + row * RowLength + c.Offset, c.Size);
    }

    public string Text(int row, string column) => StringAt(BinaryPrimitives.ReadInt64LittleEndian(Field(row, column, false)));

    public int Int(int row, string column)
    {
        var field = Field(row, column, false);
        return field.Length switch
        {
            1 => field[0],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(field),
            _ => BinaryPrimitives.ReadInt32LittleEndian(field)
        };
    }

    public bool Bool(int row, string column) => Field(row, column, false)[0] != 0;

    /// <summary>A reference to a row of another (or the same) table; null when empty.</summary>
    public int? Key(int row, string column)
    {
        var value = BinaryPrimitives.ReadUInt64LittleEndian(Field(row, column, false));
        return value == Null || value > int.MaxValue ? null : (int)value;
    }

    public List<int> Keys(int row, string column)
    {
        var field = Field(row, column, true);
        var count = BinaryPrimitives.ReadInt64LittleEndian(field);
        var offset = BinaryPrimitives.ReadInt64LittleEndian(field[8..]);
        var element = _columns[column].Type == "foreignrow" ? 16 : _columns[column].Type == "row" ? 8 : 4;
        if (count < 0 || count > 100_000 || (count > 0 && (offset < 0 || _variable + offset + count * element > _data.Length)))
            throw new InvalidDataException($"{Name}.{column}: array outside the file");
        var result = new List<int>((int)count);
        for (var i = 0; i < count; i++)
        {
            var at = _data.AsSpan((int)(_variable + offset + i * element));
            var value = element == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(at) : BinaryPrimitives.ReadUInt64LittleEndian(at);
            if (value != Null && value <= int.MaxValue) result.Add((int)value);
        }
        return result;
    }

    private string StringAt(long offset)
    {
        var start = _variable + offset;
        if (offset < 0 || start >= _data.Length) return "";
        var end = (int)start;
        while (end + 1 < _data.Length && (_data[end] != 0 || _data[end + 1] != 0)) end += 2;
        return Encoding.Unicode.GetString(_data, (int)start, end - (int)start);
    }
}
