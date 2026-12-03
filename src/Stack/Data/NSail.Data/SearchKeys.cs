// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Query;

namespace NSail.Data;

/// <summary>The indexed search seam (data.md, Indexes): an entity declares which of its columns a
/// <c>search=</c> reads, the model gives it a folded key the database computes on every write and
/// a <c>pg_trgm</c> GIN index over it, and <see cref="Search{T}"/> turns a typed term into a query
/// that index serves.</summary>
public static class SearchKeys
{
    /// <summary>The words column: the declared text columns, joined by a space and folded —
    /// lowercase, no accents, deterministic.</summary>
    public const string Column = "SearchKey";

    /// <summary>The numbers column: each declared number column reduced to its digits, every one
    /// standing between spaces so a term is matched against a whole number.</summary>
    public const string NumbersColumn = "SearchNumbers";

    const string WordsAnnotation = "NSail:SearchKey:Words";

    const string NumbersAnnotation = "NSail:SearchKey:Numbers";

    const string KeyAnnotation = "NSail:SearchKey";

    // What a number may be typed with besides its digits: «28.456.789», «20-28456789-3»,
    // «+54 (11) 4555/1234».
    const string Separators = " .-/()+";

    // Stated on every LIKE: left unsaid, the provider writes ESCAPE '' and a typed % or _ would be
    // a wildcard.
    const string Escape = "\\";

    // The letters the collation reads as one base letter and that no decomposition reaches.
    const string Stroked = "ØøŁłĐđÐðĦħŦŧı";

    const string StrokedBase = "oollddddhhtti";

    // The collation expands these; translate() maps one character to one, so a replace() after it
    // does, in both ends.
    static readonly (string Letter, string Letters)[] Expansions = [("ß", "ss"), ("æ", "ae"), ("œ", "oe")];

    static readonly Dictionary<char, char> Fold = BuildFold();

    static readonly HashSet<char> Marks = BuildMarks();

    /// <summary>Declares the entity's search key: <paramref name="words"/> are the text columns a
    /// name is looked for in, <paramref name="numbers"/> the columns a number is (a document, a
    /// phone). Both are an anonymous object of properties, as <c>HasIndex</c> takes them.</summary>
    public static EntityTypeBuilder<T> HasSearchKey<T>(
        this EntityTypeBuilder<T> entity,
        Expression<Func<T, object?>> words,
        Expression<Func<T, object?>>? numbers = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(words);

        entity.Metadata.SetAnnotation(WordsAnnotation, Members(words));

        if (numbers is not null)
        {
            entity.Metadata.SetAnnotation(NumbersAnnotation, Members(numbers));
        }

        return entity;
    }

    /// <summary>Keeps the rows whose key holds the term. A name term asks the words column for
    /// every word of it, in any order; a number term (digits and separators alone) asks the
    /// numbers column for those digits as a whole number — the words column where the entity
    /// declared no numbers. A blank term keeps every row. <typeparamref name="T"/> is the entity that declared
    /// the key, before any projection.</summary>
    public static IQueryable<T> Search<T>(this IQueryable<T> query, string? term)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(query);

        var entity = Root(query);

        if (entity?.FindProperty(Column) is null)
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} declares no search key, so Search has no column to ask. Declare one with HasSearchKey in its IDbContextSetup.");
        }

        if (string.IsNullOrWhiteSpace(term))
        {
            return query;
        }

        // One column per term, never an OR across both: the planner answers an OR of two LIKEs by
        // reading the tenant's whole slice of the index and filtering after.
        if (Digits(term) is { } digits)
        {
            if (entity.FindProperty(NumbersColumn) is null)
            {
                var text = Contains(digits);

                return query.Where(row => EF.Functions.Like(EF.Property<string>(row, Column), text, Escape));
            }

            var number = $"% {digits} %";

            return query.Where(row => EF.Functions.Like(EF.Property<string>(row, NumbersColumn), number, Escape));
        }

        foreach (var word in Folded(term).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var pattern = Contains(word);

            query = query.Where(row => EF.Functions.Like(EF.Property<string>(row, Column), pattern, Escape));
        }

        return query;
    }

    // The term folded as the key is: decomposed, its marks dropped, the table applied, then the
    // expansions.
    static string Folded(string value)
    {
        var folded = new StringBuilder(value.Length);

        foreach (var character in value.Normalize(NormalizationForm.FormD))
        {
            if (!Marks.Contains(character))
            {
                folded.Append(Fold.TryGetValue(character, out var plain) ? plain : character);
            }
        }

        foreach (var (letter, letters) in Expansions)
        {
            folded.Replace(letter, letters);
        }

        return folded.ToString();
    }

    // The pass over the whole model, run before the collation and the tenant passes: the key is
    // left out of the first (a nondeterministic collation is what makes LIKE unindexable) and its
    // index is led by the tenant in the second, as every index is.
    internal static void Apply(ModelBuilder modelBuilder)
    {
        var declared = false;

        foreach (var entity in modelBuilder.Model.GetEntityTypes().ToArray())
        {
            if (entity.FindAnnotation(WordsAnnotation)?.Value is not string[] words)
            {
                continue;
            }

            declared = true;

            var columns = new List<IMutableProperty> { Computed(entity, Column, Words(entity, words)) };
            var operators = new List<string> { "gin_trgm_ops" };

            if (entity.FindAnnotation(NumbersAnnotation)?.Value is string[] numbers)
            {
                columns.Add(Computed(entity, NumbersColumn, Numbers(entity, numbers)));
                operators.Add("gin_trgm_ops");
            }

            var index = entity.AddIndex(columns);

            index.SetMethod("gin");
            index.SetOperators(operators.ToArray());
        }

        // btree_gin is what lets the tenant's uuid lead a GIN index.
        if (declared)
        {
            modelBuilder.HasPostgresExtension("pg_trgm");
            modelBuilder.HasPostgresExtension("btree_gin");
        }
    }

    /// <summary>Whether this is one of the generated key columns: no collation, and nothing a
    /// person declares — its value is the database's, derived from the declared columns.</summary>
    public static bool IsKey(IReadOnlyProperty property)
    {
        ArgumentNullException.ThrowIfNull(property);

        return property.FindAnnotation(KeyAnnotation) is not null;
    }

    // Stored and generated, so the database computes it on every write from any door — a
    // handler, the mapper, a seed's raw SQL, an import — and computes it for every existing row
    // when the migration adds the column.
    static IMutableProperty Computed(IMutableEntityType entity, string name, string sql)
    {
        var property = entity.AddProperty(name, typeof(string));

        property.SetAnnotation(KeyAnnotation, true);
        property.SetColumnType("text");
        property.SetComputedColumnSql(sql);
        property.SetIsStored(true);

        return property;
    }

    // Each source read under the deterministic "C" collation: a column of the model-wide
    // nondeterministic one beside a [CaseSensitive] one would leave the concatenation with no
    // collation, and a regular expression refuses a nondeterministic one outright.
    static string Words(IMutableEntityType entity, string[] words)
    {
        var joined = string.Join(" || ' ' || ", words.Select(word => $"coalesce(({Source(entity, word)})::text COLLATE \"C\", '')"));
        var (from, to) = FoldTable();
        var folded = $"translate(normalize({joined}, NFD), '{from}', '{to}')";

        foreach (var (letter, letters) in Expansions)
        {
            folded = $"replace({folded}, '{letter}', '{letters}')";
        }

        return folded;
    }

    static string Numbers(IMutableEntityType entity, string[] numbers)
    {
        var digits = numbers.Select(number => $"regexp_replace(coalesce(({Source(entity, number)})::text COLLATE \"C\", ''), '[^0-9]', '', 'g')");

        return $"' ' || {string.Join(" || ' ' || ", digits)} || ' '";
    }

    static string Source(IMutableEntityType entity, string name)
    {
        var property = entity.FindProperty(name)
            ?? throw new InvalidOperationException($"{entity.DisplayName()} declares {name} in its search key, and has no such property.");

        return $"\"{property.GetColumnName()}\"";
    }

    static string[] Members<T>(Expression<Func<T, object?>> selector)
    {
        var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : selector.Body;

        var members = body switch
        {
            NewExpression created => created.Arguments,
            MemberExpression member => [member],
            _ => throw new ArgumentException("A search key names properties: x => x.Name or x => new { x.First, x.Last }.", nameof(selector)),
        };

        return members
            .Select(member => member is MemberExpression access
                ? access.Member.Name
                : throw new ArgumentException("A search key names properties: x => x.Name or x => new { x.First, x.Last }.", nameof(selector)))
            .ToArray();
    }

    static IEntityType? Root<T>(IQueryable<T> query)
    {
        var finder = new RootFinder(typeof(T));

        finder.Visit(query.Expression);

        return finder.Found;
    }

    // A number is a term of digits and separators holding at least one digit; anything with a
    // letter in it is a name, so «Óptica 9 de Julio» never asks the numbers column.
    static string? Digits(string term)
    {
        var digits = new StringBuilder();

        foreach (var character in term.Trim())
        {
            if (char.IsAsciiDigit(character))
            {
                digits.Append(character);
            }
            else if (!Separators.Contains(character, StringComparison.Ordinal))
            {
                return null;
            }
        }

        return digits.Length == 0 ? null : digits.ToString();
    }

    static string Contains(string word)
    {
        var escaped = word
            .Replace(Escape, Escape + Escape, StringComparison.Ordinal)
            .Replace("%", Escape + "%", StringComparison.Ordinal)
            .Replace("_", Escape + "_", StringComparison.Ordinal);

        return $"%{escaped}%";
    }

    // One table read by both ends — the generated column's translate() and the term's fold — so
    // the two cannot disagree, with nothing left to the database's locale. Both read the value
    // decomposed (NFD), so an accent is a mark of its own and is dropped; what is left is lowered
    // one character for one, the stroked letters taken to their base.
    static Dictionary<char, char> BuildFold()
    {
        var fold = new Dictionary<char, char>();

        for (var character = 'A'; character <= 'ӿ'; character++)
        {
            var lower = char.ToLowerInvariant(character);

            if (lower != character && character.ToString().Normalize(NormalizationForm.FormD).Length == 1)
            {
                fold[character] = lower;
            }
        }

        for (var index = 0; index < Stroked.Length; index++)
        {
            fold[Stroked[index]] = StrokedBase[index];
        }

        return fold;
    }

    // The combining diacritical marks, U+0300 to U+036F.
    static HashSet<char> BuildMarks()
    {
        var marks = new HashSet<char>();

        for (var mark = '\u0300'; mark <= '\u036F'; mark++)
        {
            marks.Add(mark);
        }

        return marks;
    }

    // translate() deletes what its from holds past the end of its to: the marks go last.
    static (string From, string To) FoldTable()
    {
        var pairs = Fold.OrderBy(pair => pair.Key).ToArray();
        var marks = Marks.Order();

        return (
            string.Concat(pairs.Select(pair => pair.Key.ToString(CultureInfo.InvariantCulture)).Concat(marks.Select(mark => mark.ToString(CultureInfo.InvariantCulture)))),
            string.Concat(pairs.Select(pair => pair.Value.ToString(CultureInfo.InvariantCulture))));
    }

    sealed class RootFinder : ExpressionVisitor
    {
        readonly Type _entity;

        public RootFinder(Type entity)
        {
            _entity = entity;
        }

        public IEntityType? Found { get; private set; }

        protected override Expression VisitExtension(Expression node)
        {
            if (Found is null && node is EntityQueryRootExpression root && root.EntityType.ClrType == _entity)
            {
                Found = root.EntityType;

                return node;
            }

            return base.VisitExtension(node);
        }
    }
}
