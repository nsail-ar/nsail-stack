// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Text;

namespace NSail.Types.Tests.Text;

public sealed class MarkdownTests
{
    [Fact]
    public void ToHtml_renders_a_link_when_the_scheme_is_one_of_the_three()
    {
        var html = Markdown.ToHtml("Read the [notice](https://example.com/n).");

        Assert.Equal("<p>Read the <a href=\"https://example.com/n\" rel=\"noopener noreferrer\">notice</a>.</p>", html);
    }

    [Theory]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("[x](/relative)")]
    public void ToHtml_leaves_a_link_of_another_scheme_as_literal_text(string markdown)
    {
        var html = Markdown.ToHtml(markdown);

        Assert.DoesNotContain("<a ", html, StringComparison.Ordinal);
    }

    // nsail#930: a chapter of the guide names another chapter by its own address, so the
    // document a page draws admits an address rooted at the app — which is the one case where
    // "/" is known to mean this host. Text on the send path still has no host to resolve it
    // against, which is the theory above.
    [Fact]
    public void ToHtml_renders_an_app_rooted_link_in_a_document()
    {
        var html = Markdown.ToHtml("It is in [Accounting](/guide/accounting).", MarkdownOptions.Document);

        Assert.Equal(
            "<p>It is in <a href=\"/guide/accounting\" rel=\"noopener noreferrer\">Accounting</a>.</p>",
            html);
    }

    [Theory]
    [InlineData("[x](//evil.example/steal)")]
    // The same protocol-relative address in the slant a browser's parser reads as the other one.
    [InlineData("[x](/\\evil.example/steal)")]
    [InlineData("[x](javascript:alert(1))")]
    public void ToHtml_leaves_an_address_that_is_not_this_app_literal_even_in_a_document(string markdown)
    {
        var html = Markdown.ToHtml(markdown, MarkdownOptions.Document);

        Assert.DoesNotContain("<a ", html, StringComparison.Ordinal);
    }

    // nsail#1370: a chapter links to one of its own sections the same way a heading's own id is
    // built — a bare fragment, no chapter in front of it — and the renderer refused every one of
    // them, admitting only an address rooted at "/". The three that ship today read as their own
    // markdown source until this case is admitted.
    [Fact]
    public void ToHtml_renders_a_same_chapter_fragment_link_in_a_document()
    {
        var html = Markdown.ToHtml("See the [QR](#el-qr-del-comprobante).", MarkdownOptions.Document);

        Assert.Equal(
            "<p>See the <a href=\"#el-qr-del-comprobante\" rel=\"noopener noreferrer\">QR</a>.</p>",
            html);
    }

    // A fragment names a place inside the document being drawn; a WhatsApp body has no document
    // to land it in, which is a sharper reason than the rooted case's missing host.
    [Fact]
    public void ToHtml_leaves_a_fragment_link_literal_where_the_caller_admits_none()
    {
        var html = Markdown.ToHtml("See the [QR](#el-qr-del-comprobante).");

        Assert.Equal("<p>See the [QR](#el-qr-del-comprobante).</p>", html);
    }

    [Fact]
    public void ToText_keeps_the_words_and_spends_the_markup()
    {
        var text = Markdown.ToText("# Title\n\nSome **bold** and *thin* words.");

        Assert.Equal("Title\n\nSome bold and thin words.", text);
    }

    [Fact]
    public void ToText_writes_a_link_as_its_text_and_its_address()
    {
        var text = Markdown.ToText("Read the [notice](https://example.com/n).");

        Assert.Equal("Read the notice (https://example.com/n).", text);
    }

    [Fact]
    public void ToText_drops_a_link_address_when_the_style_says_so()
    {
        var text = Markdown.ToText(
            "Read the [notice](https://example.com/n).",
            new MarkdownStyle { ShowsLinkAddress = false });

        Assert.Equal("Read the notice.", text);
    }

    [Fact]
    public void ToText_marks_a_list_with_the_style_own_bullet()
    {
        var text = Markdown.ToText("- One\n- Two", new MarkdownStyle { Bullet = "• " });

        Assert.Equal("• One\n• Two", text);
    }

    [Fact]
    public void ToText_numbers_an_ordered_list_from_one()
    {
        var text = Markdown.ToText("1. One\n7. Two");

        Assert.Equal("1. One\n2. Two", text);
    }

    [Fact]
    public void ToText_wraps_emphasis_in_the_style_own_delimiters()
    {
        var text = Markdown.ToText(
            "**loud** and *thin*",
            new MarkdownStyle { Bold = "*", Italic = "_" });

        Assert.Equal("*loud* and _thin_", text);
    }

    [Fact]
    public void ToText_does_not_encode_html_because_no_markup_survives_it()
    {
        var text = Markdown.ToText("a & b");

        Assert.Equal("a & b", text);
    }

    [Fact]
    public void Both_projections_answer_empty_for_nothing()
    {
        Assert.Equal(string.Empty, Markdown.ToHtml(null));
        Assert.Equal(string.Empty, Markdown.ToText("   "));
    }

    [Fact]
    public void ToHtml_draws_an_image_where_a_document_admits_one()
    {
        var html = Markdown.ToHtml("![La caja](caja.png)", MarkdownOptions.Document);

        Assert.Equal("<p><img src=\"caja.png\" alt=\"La caja\" loading=\"lazy\" /></p>", html);
    }

    [Fact]
    public void ToHtml_resolves_a_relative_image_against_the_document_own_folder()
    {
        var html = Markdown.ToHtml(
            "![La caja](caja.png)",
            MarkdownOptions.Document with { BasePath = "_content/NSail.Sales.Shared/guide/es" });

        Assert.Contains("src=\"_content/NSail.Sales.Shared/guide/es/caja.png\"", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("![x](javascript:alert(1))")]
    [InlineData("![x](data:image/png;base64,AAAA)")]
    public void ToHtml_leaves_an_image_of_another_scheme_as_literal_text(string markdown)
    {
        var html = Markdown.ToHtml(markdown, MarkdownOptions.Document);

        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
    }

    // The send path renders the same source and reads exactly what it always read: no image,
    // and an addressable link still an anchor after the bang, which is what makes the option
    // safe to add under a path nobody re-tested.
    [Fact]
    public void ToHtml_leaves_an_image_alone_where_the_caller_admits_none()
    {
        Assert.Equal(
            "<p>!<a href=\"https://example.com/caja.png\" rel=\"noopener noreferrer\">La caja</a></p>",
            Markdown.ToHtml("![La caja](https://example.com/caja.png)"));

        Assert.Equal("<p>![La caja](caja.png)</p>", Markdown.ToHtml("![La caja](caja.png)"));
    }

    [Fact]
    public void ToText_writes_an_image_as_the_characters_it_was_typed_as()
    {
        var text = Markdown.ToText("Mirá ![La caja](caja.png) acá.");

        Assert.Equal("Mirá ![La caja](caja.png) acá.", text);
    }

    [Fact]
    public void ToHtml_draws_a_pipe_table_where_a_document_admits_one()
    {
        var html = Markdown.ToHtml("| Tipo | Uso |\n|---|---|\n| A | Todo |\n| B | Nada |", MarkdownOptions.Document);

        Assert.Equal(
            "<table><thead><tr><th>Tipo</th><th>Uso</th></tr></thead>"
                + "<tbody><tr><td>A</td><td>Todo</td></tr><tr><td>B</td><td>Nada</td></tr></tbody></table>",
            html);
    }

    [Fact]
    public void ToHtml_leaves_a_pipe_table_alone_where_the_caller_admits_none()
    {
        var html = Markdown.ToHtml("| Tipo | Uso |\n|---|---|\n| A | Todo |");

        Assert.DoesNotContain("<table", html, StringComparison.Ordinal);
        Assert.Contains("| Tipo | Uso |", html, StringComparison.Ordinal);
    }

    // A pipe is an ordinary character until a rule line under it says otherwise.
    [Fact]
    public void ToHtml_reads_a_row_with_no_rule_under_it_as_a_paragraph()
    {
        var html = Markdown.ToHtml("| Tipo | Uso |\n| A | Todo |", MarkdownOptions.Document);

        Assert.DoesNotContain("<table", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ToHtml_encodes_a_table_cell_like_any_other_text()
    {
        var html = Markdown.ToHtml("| a |\n|---|\n| <script>x</script> |", MarkdownOptions.Document);

        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ToHtml_gives_every_heading_the_id_of_its_own_slug()
    {
        var html = Markdown.ToHtml("## Cobrar una Orden de trabajo", MarkdownOptions.Document);

        Assert.Equal("<h2 id=\"cobrar-una-orden-de-trabajo\">Cobrar una Orden de trabajo</h2>", html);
    }

    // An anchor belongs to a document, and the same renderer draws things that are not one — a
    // message, a wizard step's line. What they render is exactly what it was before a guide
    // needed somewhere to land.
    [Fact]
    public void ToHtml_leaves_a_heading_bare_where_nothing_can_be_linked_to()
    {
        Assert.Equal(
            "<h2>Cobrar una Orden de trabajo</h2>",
            Markdown.ToHtml("## Cobrar una Orden de trabajo"));
    }

    [Fact]
    public void Slug_strips_accents_markup_and_punctuation()
    {
        Assert.Equal("la-cotizacion-del-dolar", Markdown.Slug("La cotización del dólar"));
        Assert.Equal("registrar-una-venta-con-descuento", Markdown.Slug("Registrar una **Venta** (con descuento)"));
    }

    [Fact]
    public void Headings_reads_the_index_a_document_carries()
    {
        var headings = Markdown.Headings("## Cobrar\n\nTexto.\n\n### La cotización del dólar\n\n## Libros");

        Assert.Equal([2, 3, 2], headings.Select(heading => heading.Level));
        Assert.Equal(["Cobrar", "La cotización del dólar", "Libros"], headings.Select(heading => heading.Text));
        Assert.Equal(["cobrar", "la-cotizacion-del-dolar", "libros"], headings.Select(heading => heading.Slug));
    }

    [Fact]
    public void An_explicit_id_is_the_heading_slug_and_its_marker_shows_nowhere()
    {
        const string markdown = "## Kiosk mode {#modo-kiosco}\n\nTexto.\n\n## Kiosk mode\n\n## Kiosk mode";

        var heading = Markdown.Headings(markdown)[0];

        Assert.Equal("modo-kiosco", heading.Slug);
        Assert.Equal("Kiosk mode", heading.Text);
        Assert.StartsWith("<h2 id=\"modo-kiosco\">Kiosk mode</h2>", Markdown.ToHtml(markdown, MarkdownOptions.Document), StringComparison.Ordinal);
        Assert.DoesNotContain("{#", Markdown.ToText(markdown), StringComparison.Ordinal);
        Assert.Equal(["modo-kiosco", "kiosk-mode", "kiosk-mode-1"], Markdown.Headings(markdown).Select(h => h.Slug));
    }

    // The index and the anchors it points at are one derivation: every slug the reader hands
    // out has an id in the rendered document under exactly that name.
    [Fact]
    public void Every_heading_slug_names_an_id_the_html_carries()
    {
        const string markdown = "## Registrar una **Venta** (con descuento)\n\nTexto.\n\n### La cotización del dólar";

        var html = Markdown.ToHtml(markdown, MarkdownOptions.Document);

        foreach (var heading in Markdown.Headings(markdown))
        {
            Assert.Contains($"id=\"{heading.Slug}\"", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ToHtml_keeps_an_asterisk_in_an_address_out_of_emphasis()
    {
        var html = Markdown.ToHtml("[docs](https://x.com/a*b) is *great*");

        Assert.Equal("<p><a href=\"https://x.com/a*b\" rel=\"noopener noreferrer\">docs</a> is <em>great</em></p>", html);
    }

    [Fact]
    public void ToHtml_gives_repeated_headings_distinct_ids_and_Headings_points_at_each()
    {
        var source = "## Setup\n\n## Setup\n\n## Setup";
        var html = Markdown.ToHtml(source, MarkdownOptions.Document);
        var slugs = Markdown.Headings(source).Select(heading => heading.Slug).ToArray();

        Assert.Equal(["setup", "setup-1", "setup-2"], slugs);
        Assert.All(slugs, slug => Assert.Contains($"id=\"{slug}\"", html, StringComparison.Ordinal));
    }

    [Fact]
    public void ToHtml_draws_a_code_span_in_a_document()
    {
        var html = Markdown.ToHtml("Escaneá `RB-2140`", MarkdownOptions.Document);

        Assert.Equal($"<p>{System.Net.WebUtility.HtmlEncode("Escaneá")} <code>RB-2140</code></p>", html);
    }

    [Theory]
    [InlineData("agregale ` --kiosk-printing`", "<p>agregale <code> --kiosk-printing</code></p>")]
    [InlineData("` x `", "<p><code>x</code></p>")]
    [InlineData("`  `", "<p><code>  </code></p>")]
    [InlineData("``a ` b``", "<p><code>a ` b</code></p>")]
    public void ToHtml_strips_one_space_from_a_code_span_only_when_both_ends_carry_one(string markdown, string expected)
    {
        Assert.Equal(expected, Markdown.ToHtml(markdown, MarkdownOptions.Document));
    }

    [Theory]
    [InlineData("`**no**`", "<p><code>**no**</code></p>")]
    [InlineData("`*no*`", "<p><code>*no*</code></p>")]
    [InlineData("`[a](https://x.com)`", "<p><code>[a](https://x.com)</code></p>")]
    [InlineData("`![a](a.png)`", "<p><code>![a](a.png)</code></p>")]
    [InlineData("`<b>`", "<p><code>&lt;b&gt;</code></p>")]
    [InlineData("**`x`** and `*` *y*", "<p><strong><code>x</code></strong> and <code>*</code> <em>y</em></p>")]
    public void ToHtml_reads_nothing_inside_a_code_span_as_markup(string markdown, string expected)
    {
        Assert.Equal(expected, Markdown.ToHtml(markdown, MarkdownOptions.Document));
    }

    [Theory]
    [InlineData("a ` b", "<p>a ` b</p>")]
    [InlineData("``a` b", "<p>``a` b</p>")]
    [InlineData("a ` b `c`", "<p>a <code>b</code>c`</p>")]
    public void ToHtml_leaves_a_backtick_with_no_partner_as_the_literal_character(string markdown, string expected)
    {
        Assert.Equal(expected, Markdown.ToHtml(markdown, MarkdownOptions.Document));
    }

    [Fact]
    public void Prose_text_and_slugs_keep_the_backticks_their_author_typed()
    {
        Assert.Equal("<p>run `--kiosk-printing` <em>now</em></p>", Markdown.ToHtml("run `--kiosk-printing` *now*"));
        Assert.Equal("run `--kiosk-printing`", Markdown.ToText("run `--kiosk-printing`", MarkdownStyle.Plain).TrimEnd('\n'));

        var source = "## Usar `--kiosk-printing`";

        Assert.Equal(Markdown.Slug("Usar `--kiosk-printing`"), Markdown.Headings(source)[0].Slug);
        Assert.Equal("Usar `--kiosk-printing`", Markdown.Headings(source)[0].Text);
        Assert.Contains($"id=\"{Markdown.Headings(source)[0].Slug}\"", Markdown.ToHtml(source, MarkdownOptions.Document), StringComparison.Ordinal);
    }

    // A ruling question's options sit under each numbered point, as GitHub draws them.
    [Fact]
    public void ToHtml_nests_a_list_indented_under_an_item_and_the_outer_list_keeps_counting()
    {
        var html = Markdown.ToHtml("1. **Dónde espera.**\n   - a) Backlog\n   - b) Ready\n2. **Quién.**\n   - a) Gru");

        Assert.Equal(
            "<ol><li><strong>D&#243;nde espera.</strong><ul><li>a) Backlog</li><li>b) Ready</li></ul></li>"
            + "<li><strong>Qui&#233;n.</strong><ul><li>a) Gru</li></ul></li></ol>",
            html);
    }

    [Theory]
    [InlineData("- a\n  - b\n    - c", "<ul><li>a<ul><li>b<ul><li>c</li></ul></li></ul></li></ul>")]
    [InlineData("1. a\n   1. b\n      1. c", "<ol><li>a<ol><li>b<ol><li>c</li></ol></li></ol></li></ol>")]
    [InlineData("- a\n  1. b\n     - c", "<ul><li>a<ol><li>b<ul><li>c</li></ul></li></ol></li></ul>")]
    public void ToHtml_nests_lists_at_any_depth_and_of_either_kind(string markdown, string expected)
    {
        Assert.Equal(expected, Markdown.ToHtml(markdown));
    }

    [Fact]
    public void ToHtml_continues_an_item_with_an_indented_line_that_is_no_marker()
    {
        var html = Markdown.ToHtml("1. one\n   more of one\n   - a\n   after a\n2. two");

        Assert.Equal("<ol><li>one more of one<ul><li>a</li></ul>after a</li><li>two</li></ol>", html);
    }

    [Fact]
    public void ToHtml_keeps_an_item_whole_across_a_blank_line_indented_into_it()
    {
        var html = Markdown.ToHtml("1. one\n\n   - a\n2. two");

        Assert.Equal("<ol><li>one<ul><li>a</li></ul></li><li>two</li></ol>", html);
    }

    [Fact]
    public void ToHtml_draws_each_part_of_an_item_a_blank_line_split_as_a_paragraph()
    {
        var html = Markdown.ToHtml("- one\n\n  more");

        Assert.Equal("<ul><li><p>one</p><p>more</p></li></ul>", html);
    }

    // A ruling comment parts its numbered points with a blank line; the list counts on across it.
    [Fact]
    public void ToHtml_keeps_one_list_across_a_blank_line_before_a_sibling_and_draws_it_loose()
    {
        Assert.Equal("<ol><li><p>uno</p></li><li><p>dos</p></li></ol>", Markdown.ToHtml("1. uno\n\n2. dos"));

        Assert.Equal(
            "<ol><li><p><strong>One.</strong></p><ul><li>a) x</li></ul></li><li><p><strong>Two.</strong></p><ul><li>a) y</li></ul></li></ol>",
            Markdown.ToHtml("1. **One.**\n   - a) x\n\n2. **Two.**\n   - a) y"));
    }

    [Fact]
    public void ToHtml_ends_the_list_at_a_blank_line_before_a_marker_of_the_other_kind()
    {
        Assert.Equal("<ol><li>uno</li></ol><ul><li>dos</li></ul>", Markdown.ToHtml("1. uno\n\n- dos"));
    }

    [Fact]
    public void ToText_keeps_the_blank_line_between_the_items_of_a_loose_list_and_counts_on()
    {
        Assert.Equal("1. uno\n\n2. dos", Markdown.ToText("1. uno\n\n2. dos"));
        Assert.Equal("• a\n\n• b", Markdown.ToText("- a\n\n- b", new MarkdownStyle { Bullet = "• " }));
    }

    [Fact]
    public void ToHtml_ends_the_list_at_a_line_indented_short_of_the_content_column()
    {
        var html = Markdown.ToHtml("1. one\n  - a");

        Assert.Equal("<ol><li>one</li></ol><p>  - a</p>", html);
    }

    // A comment quotes or tabulates inside a point as often as at the margin.
    [Fact]
    public void ToHtml_draws_a_quote_indented_under_an_item_as_a_quote_inside_it()
    {
        var html = Markdown.ToHtml("1. one\n   > said\n   > twice\n   after\n2. two");

        Assert.Equal("<ol><li>one<blockquote><p>said twice</p></blockquote>after</li><li>two</li></ol>", html);
    }

    [Fact]
    public void ToHtml_draws_a_table_indented_under_an_item_as_a_table_inside_it()
    {
        var html = Markdown.ToHtml("- item\n  | a | b |\n  |---|---|\n  | 1 | 2 |\n- next", MarkdownOptions.Document);

        Assert.Equal(
            "<ul><li>item<table><thead><tr><th>a</th><th>b</th></tr></thead><tbody><tr><td>1</td><td>2</td></tr></tbody></table></li>"
            + "<li>next</li></ul>",
            html);
    }

    [Fact]
    public void ToHtml_keeps_an_indented_table_as_text_where_tables_are_not_admitted()
    {
        Assert.Equal("<ul><li>item | a | b | |---|---|</li></ul>", Markdown.ToHtml("- item\n  | a | b |\n  |---|---|"));
    }

    [Fact]
    public void ToText_puts_a_quote_under_an_item_on_its_own_lines_beneath_it()
    {
        Assert.Equal("- one\n  > said\n- two", Markdown.ToText("- one\n  > said\n- two"));
    }

    [Fact]
    public void ToText_puts_each_nested_item_on_its_own_line_under_its_parent()
    {
        var text = Markdown.ToText(
            "1. One\n   - a\n     1. x\n     7. y\n   - b\n9. Two",
            new MarkdownStyle { Bullet = "• " });

        Assert.Equal("1. One\n  • a\n    1. x\n    2. y\n  • b\n2. Two", text);
    }
}
