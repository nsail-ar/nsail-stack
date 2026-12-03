// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NSail.Sample.Migrations;

/// <inheritdoc />
public partial class ContactSearchKey : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterDatabase()
            .Annotation("Npgsql:CollationDefinition:case_insensitive", "und-u-ks-level1,und-u-ks-level1,icu,False")
            .Annotation("Npgsql:CollationSchemasResolved", true)
            .Annotation("Npgsql:PostgresExtension:btree_gin", ",,")
            .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,")
            .OldAnnotation("Npgsql:CollationDefinition:case_insensitive", "und-u-ks-level1,und-u-ks-level1,icu,False")
            .OldAnnotation("Npgsql:CollationSchemasResolved", true);

        migrationBuilder.AddColumn<string>(
            name: "SearchKey",
            table: "Contacts",
            type: "text",
            nullable: true,
            computedColumnSql: "replace(replace(replace(translate(normalize(coalesce((\"Name\")::text COLLATE \"C\", '') || ' ' || coalesce((\"Email\")::text COLLATE \"C\", ''), NFD), 'ABCDEFGHIJKLMNOPQRSTUVWXYZÆÐØÞðøĐđĦħıĲĿŁłŊŒŦŧƁƂƄƆƇƉƊƋƎƏƐƑƓƔƖƗƘƜƝƟƢƤƦƧƩƬƮƱƲƳƵƷƸƼǄǅǇǈǊǋǤǱǲǶǷȜȠȢȤȺȻȽȾɁɃɄɅɆɈɊɌɎͰͲͶͿΑΒΓΔΕΖΗΘΙΚΛΜΝΞΟΠΡΣΤΥΦΧΨΩςϏϘϚϜϞϠϢϤϦϨϪϬϮϴϷϹϺϽϾϿЂЄЅІЈЉЊЋЏАБВГДЕЖЗИКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯѠѢѤѦѨѪѬѮѰѲѴѸѺѼѾҀҊҌҎҐҒҔҖҘҚҜҞҠҢҤҦҨҪҬҮҰҲҴҶҸҺҼҾӀӃӅӇӉӋӍӔӘӠӨӶӺӼӾ̴̵̶̷̸̡̢̧̨̛̖̗̘̙̜̝̞̟̠̣̤̥̦̩̪̫̬̭̮̯̰̱̲̳̹̺̻̼͇͈͉͍͎̀́̂̃̄̅̆̇̈̉̊̋̌̍̎̏̐̑̒̓̔̽̾̿̀́͂̓̈́͆͊͋͌̕̚ͅ͏͓͔͕͖͙͚͐͑͒͗͛ͣͤͥͦͧͨͩͪͫͬͭͮͯ͘͜͟͢͝͞͠͡', 'abcdefghijklmnopqrstuvwxyzædoþdoddhhiĳŀllŋœttɓƃƅɔƈɖɗƌǝəɛƒɠɣɩɨƙɯɲɵƣƥʀƨʃƭʈʊʋƴƶʒƹƽǆǆǉǉǌǌǥǳǳƕƿȝƞȣȥⱥȼƚⱦɂƀʉʌɇɉɋɍɏͱͳͷϳαβγδεζηθικλμνξοπρστυφχψωσϗϙϛϝϟϡϣϥϧϩϫϭϯθϸϲϻͻͼͽђєѕіјљњћџабвгдежзиклмнопрстуфхцчшщъыьэюяѡѣѥѧѩѫѭѯѱѳѵѹѻѽѿҁҋҍҏґғҕҗҙқҝҟҡңҥҧҩҫҭүұҳҵҷҹһҽҿӏӄӆӈӊӌӎӕәӡөӷӻӽӿ'), 'ß', 'ss'), 'æ', 'ae'), 'œ', 'oe')",
            stored: true);

        migrationBuilder.AddColumn<string>(
            name: "SearchNumbers",
            table: "Contacts",
            type: "text",
            nullable: true,
            computedColumnSql: "' ' || regexp_replace(coalesce((\"Phone\")::text COLLATE \"C\", ''), '[^0-9]', '', 'g') || ' '",
            stored: true);

        migrationBuilder.CreateIndex(
            name: "IX_Contacts_TenantId_SearchKey_SearchNumbers",
            table: "Contacts",
            columns: new[] { "TenantId", "SearchKey", "SearchNumbers" })
            .Annotation("Npgsql:IndexMethod", "gin")
            .Annotation("Npgsql:IndexOperators", new[] { "", "gin_trgm_ops", "gin_trgm_ops" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Contacts_TenantId_SearchKey_SearchNumbers",
            table: "Contacts");

        migrationBuilder.DropColumn(
            name: "SearchKey",
            table: "Contacts");

        migrationBuilder.DropColumn(
            name: "SearchNumbers",
            table: "Contacts");

        migrationBuilder.AlterDatabase()
            .Annotation("Npgsql:CollationDefinition:case_insensitive", "und-u-ks-level1,und-u-ks-level1,icu,False")
            .Annotation("Npgsql:CollationSchemasResolved", true)
            .OldAnnotation("Npgsql:CollationDefinition:case_insensitive", "und-u-ks-level1,und-u-ks-level1,icu,False")
            .OldAnnotation("Npgsql:CollationSchemasResolved", true)
            .OldAnnotation("Npgsql:PostgresExtension:btree_gin", ",,")
            .OldAnnotation("Npgsql:PostgresExtension:pg_trgm", ",,");
    }
}
