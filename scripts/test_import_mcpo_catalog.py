import tempfile
import unittest
from pathlib import Path
from import_mcpo_catalog import convert, write_private_output


class CatalogImportTests(unittest.TestCase):
    def test_stdio_preserves_arguments_environment_and_filters(self):
        result = convert({"mcpServers": {"files": {"command": "server", "args": ["C:/allowed root"],
            "env": {"DATA_ROOT": "private"}, "include_tools": ["read_file"]}}})
        entry = result["Plugins"]["ToolAgent"]["McpServers"][0]
        self.assertEqual(entry["Arguments"], ["C:/allowed root"])
        self.assertEqual(entry["Environment"], {"DATA_ROOT": "private"})
        self.assertEqual(entry["IncludeTools"], ["read_file"])

    def test_http_preserves_auth_and_transport(self):
        entry = convert({"mcpServers": {"kanban": {"url": "https://example.com/mcp", "type": "sse",
            "headers": {"Authorization": "Bearer fixture"}}}})["Plugins"]["ToolAgent"]["McpServers"][0]
        self.assertEqual(entry["Transport"], "Http")
        self.assertEqual(entry["Headers"]["Authorization"], "Bearer fixture")

    def test_duplicate_aliases_and_conflicting_filters_fail(self):
        with self.assertRaises(ValueError):
            convert({"mcpServers": {"one": {"command": "server"}, "two": {"command": "server"}}})
        with self.assertRaises(ValueError):
            convert({"mcpServers": {"one": {"command": "server", "include_tools": ["x"], "exclude_tools": ["y"]}}})

    def test_disabled_entries_do_not_start(self):
        self.assertEqual(convert({"mcpServers": {"inactive": {"disabled": True}}})["Plugins"]["ToolAgent"]["McpServers"], [])

    def test_malformed_or_ambiguous_input_fails(self):
        for source in [{"command": "x", "url": "https://example.com"}, {"command": "x", "args": "shell text"},
                       {"url": "https://user:password@example.com/mcp"}, {"env": {}}, {"url": "file:///private"}]:
            with self.subTest(source=source), self.assertRaises(ValueError):
                convert({"mcpServers": {"bad": source}})

    def test_output_cannot_overwrite_or_enter_a_checkout(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            target = root / "private.json"
            write_private_output(target, {})
            with self.assertRaises(FileExistsError):
                write_private_output(target, {})
            (root / ".git").write_text("gitdir: fixture")
            with self.assertRaises(ValueError):
                write_private_output(root / "another.json", {})


if __name__ == "__main__":
    unittest.main()
