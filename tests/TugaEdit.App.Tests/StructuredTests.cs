using TugaEdit.Core.Structured;

namespace TugaEdit.App.Tests;

/// <summary>Phase 6, without UI: JSON / YAML / XML trees and changes that keep the rest of the text as it was.</summary>
public sealed class StructuredTests
{
    private static StructuredNode Node(StructuredFormat format, string text, params int[] path)
    {
        var doc = format.Parse(text);
        Assert.Null(doc.Error);
        return doc.Find(path) ?? throw new InvalidOperationException("no node at " + string.Join("/", path));
    }

    // ---------------------------------------------------------------- JSON

    private const string JsonText = "{\n  // settings\n  \"name\": \"shop\",\n  \"port\": 8080,\n  \"tags\": [\"a\", \"b\"],\n  \"db\": {\n    \"host\": \"localhost\"\n  }\n}\n";

    [Fact]
    public void Json_is_read_with_kinds_keys_and_comments()
    {
        var root = StructuredFormat.Json.Parse(JsonText).Root!;
        Assert.Equal(["name", "port", "tags", "db"], root.Children.Select(c => c.Key));
        Assert.Equal([StructuredKind.String, StructuredKind.Number, StructuredKind.Array, StructuredKind.Object], root.Children.Select(c => c.Kind));
        Assert.Equal("localhost", root.Children[3].Children[0].Value);
        Assert.Equal("\"port\": 8080", JsonText[root.Children[1].Start..root.Children[1].End]);

        var bad = StructuredFormat.Json.Parse("{\"a\": 1,, }");
        Assert.NotNull(bad.Error);
        Assert.Equal(8, bad.ErrorOffset); // the second comma
        Assert.Null(StructuredFormat.Json.Parse("[1, 2,]").Error); // trailing comma, as in settings files
        Assert.Equal("é\n", StructuredFormat.Json.Parse("\"\\u00e9\\n\"").Root!.Value);
    }

    [Fact]
    public void Json_values_names_and_types_change_in_place()
    {
        var json = StructuredFormat.Json;
        Assert.Contains("\"name\": \"loja \\\"x\\\"\",", json.SetValue(JsonText, Node(json, JsonText, 0), "loja \"x\"", StructuredKind.String));
        Assert.Contains("\"port\": 9090,", json.SetValue(JsonText, Node(json, JsonText, 1), "9090", StructuredKind.Number));
        Assert.Throws<FormatException>(() => json.SetValue(JsonText, Node(json, JsonText, 1), "abc", StructuredKind.Number));
        Assert.Contains("\"port\": \"8080\",", json.SetValue(JsonText, Node(json, JsonText, 1), "8080", StructuredKind.String));
        Assert.Contains("\"tags\": {},", json.SetValue(JsonText, Node(json, JsonText, 2), "", StructuredKind.Object));
        var renamed = json.Rename(JsonText, Node(json, JsonText, 1), "listen");
        Assert.Equal(JsonText.Replace("\"port\"", "\"listen\""), renamed);
    }

    [Fact]
    public void Json_delete_insert_duplicate_and_move_keep_commas_and_layout()
    {
        var json = StructuredFormat.Json;
        Assert.Equal(JsonText.Replace("\"name\": \"shop\",\n  ", ""), json.Delete(JsonText, Node(json, JsonText, 0)));
        Assert.Equal(JsonText.Replace(",\n  \"db\": {\n    \"host\": \"localhost\"\n  }", ""), json.Delete(JsonText, Node(json, JsonText, 3)));
        Assert.Contains("\"tags\": [\"a\"],", json.Delete(JsonText, Node(json, JsonText, 2, 1)));
        Assert.Equal("{\"tags\": []}", json.Delete("{\"tags\": [\"a\"]}", Node(json, "{\"tags\": [\"a\"]}", 0, 0)));

        Assert.Contains("[\"a\", \"b\", \"\"]", json.Insert(JsonText, Node(json, JsonText, 2), 2, null, StructuredKind.String));
        Assert.Contains("\"host\": \"localhost\",\n    \"port\": 0\n  }", json.Insert(JsonText, Node(json, JsonText, 3), 1, "port", StructuredKind.Number));
        Assert.Equal("{\"a\": {\n  \"k\": true\n}}", json.SetValue(
            json.Insert("{\"a\": {}}", Node(json, "{\"a\": {}}", 0), 0, "k", StructuredKind.Boolean),
            Node(json, "{\"a\": {\n  \"k\": false\n}}", 0, 0), "true", StructuredKind.Boolean));

        Assert.Contains("[\"a\", \"a\", \"b\"]", json.Duplicate(JsonText, Node(json, JsonText, 2, 0)));
        Assert.Contains("\"port\": 8080,\n  \"port_copy\": 8080,", json.Duplicate(JsonText, Node(json, JsonText, 1)));

        var moved = json.Move(JsonText, Node(json, JsonText, 2), Node(json, JsonText), 0);
        Assert.StartsWith("{\n  // settings\n  \"tags\": [\"a\", \"b\"],\n  \"name\": \"shop\",\n  \"port\": 8080,\n  \"db\"", moved);
        Assert.Null(json.Parse(moved).Error);
        var down = json.Move(JsonText, Node(json, JsonText, 0), Node(json, JsonText), 2); // after "port"
        Assert.Equal(["port", "name", "tags", "db"], json.Parse(down).Root!.Children.Select(c => c.Key));
        var outOfDb = json.Move(JsonText, Node(json, JsonText, 3, 0), Node(json, JsonText), 0);
        Assert.Equal(["host", "name", "port", "tags", "db"], json.Parse(outOfDb).Root!.Children.Select(c => c.Key));
        Assert.Equal(JsonText, json.Move(JsonText, Node(json, JsonText, 1), Node(json, JsonText), 2)); // where it already is
        Assert.False(json.CanMove(Node(json, JsonText, 3), Node(json, JsonText, 3)));
        Assert.False(json.CanMove(Node(json, JsonText, 1), Node(json, JsonText, 2))); // member into an array
    }

    // ---------------------------------------------------------------- YAML

    private const string YamlText =
        "# shop config\nname: shop\nport: 8080\ndebug: true\ntags:\n  - web\n  - api   # main\ndb:\n  host: localhost\n  user: \"root\"\nempty:\n";

    [Fact]
    public void Yaml_is_read_with_resolved_types()
    {
        var root = StructuredFormat.Yaml.Parse(YamlText).Root!;
        Assert.Equal(["name", "port", "debug", "tags", "db", "empty"], root.Children.Select(c => c.Key));
        Assert.Equal([StructuredKind.String, StructuredKind.Number, StructuredKind.Boolean, StructuredKind.Array, StructuredKind.Object, StructuredKind.Null],
            root.Children.Select(c => c.Kind));
        Assert.Equal("root", root.Children[4].Children[1].Value);
        Assert.Equal('"', root.Children[4].Children[1].Quote);

        Assert.NotNull(StructuredFormat.Yaml.Parse("a: [1, 2\nb: 3").Error);
        Assert.NotNull(StructuredFormat.Yaml.Parse("a: 1\n---\nb: 2\n").Warning);
        Assert.Null(StructuredFormat.Yaml.Parse("").Root);
    }

    [Fact]
    public void Yaml_values_keep_their_quotes_and_get_quotes_when_needed()
    {
        var yaml = StructuredFormat.Yaml;
        Assert.Contains("\nname: \"a: b\"\n", yaml.SetValue(YamlText, Node(yaml, YamlText, 0), "a: b", StructuredKind.String));
        Assert.Contains("\nname: \"123\"\n", yaml.SetValue(YamlText, Node(yaml, YamlText, 0), "123", StructuredKind.String));
        Assert.Contains("\nname: loja\n", yaml.SetValue(YamlText, Node(yaml, YamlText, 0), "loja", StructuredKind.String));
        Assert.Contains("  user: \"admin\"\n", yaml.SetValue(YamlText, Node(yaml, YamlText, 4, 1), "admin", StructuredKind.String));
        Assert.Contains("\nport: 9090\n", yaml.SetValue(YamlText, Node(yaml, YamlText, 1), "9090", StructuredKind.Number));
        Assert.Contains("\nname: |-\n  line1\n  line2\nport:", yaml.SetValue(YamlText, Node(yaml, YamlText, 0), "line1\nline2", StructuredKind.String));
        Assert.EndsWith("\nempty: x\n", yaml.SetValue(YamlText, Node(yaml, YamlText, 5), "x", StructuredKind.String));
        Assert.Contains("\ntags: none   # main\ndb:", yaml.SetValue(YamlText, Node(yaml, YamlText, 3), "none", StructuredKind.String));
        Assert.Contains("\ndatabase:\n  host:", yaml.Rename(YamlText, Node(yaml, YamlText, 4), "database"));

        var edited = yaml.SetValue(YamlText, Node(yaml, YamlText, 0), "line1\nline2", StructuredKind.String);
        Assert.Equal("line1\nline2", yaml.Parse(edited).Root!.Children[0].Value);
    }

    [Fact]
    public void Yaml_blocks_change_line_by_line()
    {
        var yaml = StructuredFormat.Yaml;
        Assert.Equal(YamlText.Replace("debug: true\n", ""), yaml.Delete(YamlText, Node(yaml, YamlText, 2)));
        Assert.Equal(YamlText.Replace("  - web\n", ""), yaml.Delete(YamlText, Node(yaml, YamlText, 3, 0)));
        Assert.Equal(YamlText.Replace("  user: \"root\"\n", ""), yaml.Delete(YamlText, Node(yaml, YamlText, 4, 1)));
        Assert.Equal("a: {}\nc: 2\n", yaml.Delete("a:\n  b: 1\nc: 2\n", Node(yaml, "a:\n  b: 1\nc: 2\n", 0, 0)));

        Assert.Contains("  - api   # main\n  - ''\ndb:", yaml.Insert(YamlText, Node(yaml, YamlText, 3), 2, null, StructuredKind.String));
        Assert.Contains("db:\n  port: 0\n  host: localhost", yaml.Insert(YamlText, Node(yaml, YamlText, 4), 0, "port", StructuredKind.Number));
        Assert.Equal("a:\n  x: ''\n", yaml.Insert("a: {}\n", Node(yaml, "a: {}\n", 0), 0, "x", StructuredKind.String));
        Assert.Equal("a:\n  - 0\n", yaml.Insert("a: []\n", Node(yaml, "a: []\n", 0), 0, null, StructuredKind.Number));

        var copied = yaml.Duplicate(YamlText, Node(yaml, YamlText, 4));
        Assert.Contains("db:\n  host: localhost\n  user: \"root\"\ndb_copy:\n  host: localhost\n  user: \"root\"\nempty:", copied);

        const string items = "items:\n  - name: a\n    qty: 1\n  - name: b\n    qty: 2\n";
        Assert.Equal("items:\n  - qty: 1\n  - name: b\n    qty: 2\n", yaml.Delete(items, Node(yaml, items, 0, 0, 0)));
        Assert.Equal("items:\n  - name: b\n    qty: 2\n  - name: a\n    qty: 1\n", yaml.Move(items, Node(yaml, items, 0, 1), Node(yaml, items, 0), 0));
        Assert.Equal("items:\n  - name: a\n    qty: 1\n  - name: a\n    qty: 1\n  - name: b\n    qty: 2\n",
            yaml.Duplicate(items, Node(yaml, items, 0, 0)));
    }

    [Fact]
    public void Yaml_flow_collections_change_like_json()
    {
        var yaml = StructuredFormat.Yaml;
        const string text = "tags: [a, b]\npoint: {x: 1, y: 2}\n";
        Assert.Equal("tags: [a, b, '']\npoint: {x: 1, y: 2}\n", yaml.Insert(text, Node(yaml, text, 0), 2, null, StructuredKind.String));
        Assert.Equal("tags: [b]\npoint: {x: 1, y: 2}\n", yaml.Delete(text, Node(yaml, text, 0, 0)));
        Assert.Equal("tags: [a, b]\npoint: {x: 1, y: 2, z: 0}\n", yaml.Insert(text, Node(yaml, text, 1), 2, "z", StructuredKind.Number));
        Assert.Equal("tags: [a, \"c, d\"]\npoint: {x: 1, y: 2}\n", yaml.SetValue(text, Node(yaml, text, 0, 1), "c, d", StructuredKind.String));
    }

    // ---------------------------------------------------------------- XML

    private const string XmlText =
        "<?xml version=\"1.0\"?>\n<!-- shop -->\n<shop name=\"Loja\" open=\"true\">\n  <item id=\"1\">Pão</item>\n  <item id=\"2\" />\n  <note>a &amp; b</note>\n</shop>\n";

    [Fact]
    public void Xml_is_read_as_attributes_then_content()
    {
        var root = StructuredFormat.Xml.Parse(XmlText).Root!;
        Assert.Equal("shop", root.Key);
        Assert.Equal(["name", "open", "item", "item", "note"], root.Children.Select(c => c.Key));
        Assert.Equal("Pão", root.Children[2].Value);
        Assert.Equal("", root.Children[3].Value);
        Assert.Equal("a & b", root.Children[4].Value);
        Assert.Empty(root.Children[4].Children);

        var mixed = StructuredFormat.Xml.Parse("<p>Hello <b>you</b>!</p>").Root!;
        Assert.Equal([StructuredKind.Text, StructuredKind.Element, StructuredKind.Text], mixed.Children.Select(c => c.Kind));
        Assert.Null(mixed.Value);

        var bad = StructuredFormat.Xml.Parse("<a><b></a>");
        Assert.Contains("</b>", bad.Error);
    }

    [Fact]
    public void Xml_changes_escape_and_keep_the_layout()
    {
        var xml = StructuredFormat.Xml;
        Assert.Contains("<note>x &lt; y</note>", xml.SetValue(XmlText, Node(xml, XmlText, 4), "x < y", StructuredKind.String));
        Assert.Contains("<item id=\"2\">Leite</item>", xml.SetValue(XmlText, Node(xml, XmlText, 3), "Leite", StructuredKind.String));
        Assert.Contains("name=\"A &quot;B&quot;\"", xml.SetValue(XmlText, Node(xml, XmlText, 0), "A \"B\"", StructuredKind.String));
        Assert.Contains("<product id=\"1\">Pão</product>", xml.Rename(XmlText, Node(xml, XmlText, 2), "product"));
        Assert.Throws<FormatException>(() => xml.Rename(XmlText, Node(xml, XmlText, 2), "1 bad"));

        Assert.Equal(XmlText.Replace("  <item id=\"2\" />\n", ""), xml.Delete(XmlText, Node(xml, XmlText, 3)));
        Assert.Contains("<shop name=\"Loja\">", xml.Delete(XmlText, Node(xml, XmlText, 1)));

        Assert.Contains("  <note>a &amp; b</note>\n  <item />\n</shop>", xml.Insert(XmlText, Node(xml, XmlText), 5, "item", StructuredKind.Element));
        Assert.Contains("<shop name=\"Loja\" open=\"true\" lang=\"\">", xml.Insert(XmlText, Node(xml, XmlText), 2, "lang", StructuredKind.Attribute));
        Assert.Contains("<item id=\"2\">\n    <x />\n  </item>", xml.Insert(XmlText, Node(xml, XmlText, 3), 1, "x", StructuredKind.Element));
        Assert.Contains("<item id=\"1\">Pão</item>\n  <item id=\"1\">Pão</item>\n  <item id=\"2\" />",
            xml.Duplicate(XmlText, Node(xml, XmlText, 2)));
        Assert.Contains("open=\"true\" open_copy=\"true\"", xml.Duplicate(XmlText, Node(xml, XmlText, 1)));

        var moved = xml.Move(XmlText, Node(xml, XmlText, 4), Node(xml, XmlText), 2);
        Assert.Contains("open=\"true\">\n  <note>a &amp; b</note>\n  <item id=\"1\">", moved);
        Assert.Null(xml.Parse(moved).Error);
    }
}
