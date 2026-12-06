"""Check that desktop ComboBoxes inherit the shared item-container theme."""

from pathlib import Path
import re
import unittest
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
DESKTOP = ROOT / "Desktop"
THEME = DESKTOP / "Theming/Controls/ComboBox.axaml"
WORKSPACE_URI = "avares://MeowChan/Desktop/WorkspaceStyles.axaml"
THEME_URI = "avares://MeowChan/Desktop/Theming/Controls/ComboBox.axaml"
XAML_KEY = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"
CONTROL = re.compile(r"\b(?:ComboBox|ComboBoxItem|PrefixedComboBox|WindowMaterialChoice)\b")
DERIVED = re.compile(r"\bclass\s+(\w+)\s*:\s*(ComboBox(?:Item)?)\b([^{]*\{[^}]*)")
OVERRIDES = {"Theme", "Template", "ItemContainerTheme"}


def nodes(file):
    return ET.parse(file).iter()


def local_name(node):
    return node.tag.rsplit("}", 1)[-1]


class ComboBoxPopupContractTests(unittest.TestCase):
    def test_application_loads_the_shared_combo_box_and_item_themes(self):
        for app in (ROOT / "App.axaml", ROOT / "samples/MeowChan.SettingsComparison/App.axaml"):
            self.assertIn(WORKSPACE_URI, [node.get("Source") for node in nodes(app)])
        self.assertIn(THEME_URI, [node.get("Source") for node in nodes(DESKTOP / "WorkspaceStyles.axaml")])

        themes = {node.get(XAML_KEY): node for node in nodes(THEME) if local_name(node) == "ControlTheme"}
        combo = themes["{x:Type ComboBox}"]
        item = themes["Workspace.ComboBoxItem"]
        self.assertEqual("ComboBox", combo.get("TargetType"))
        self.assertEqual("ComboBoxItem", item.get("TargetType"))
        bindings = [node.get("Value") for node in combo if node.get("Property") == "ItemContainerTheme"]
        self.assertEqual(["{DynamicResource Workspace.ComboBoxItem}"], bindings)
        self.assertTrue(any(node.get("Property") == "Template" for node in item))

    def test_desktop_xaml_does_not_replace_combo_box_container_themes(self):
        files = [ROOT / "App.axaml", *DESKTOP.rglob("*.axaml"),
                 *(ROOT / "samples/MeowChan.SettingsComparison").rglob("*.axaml")]
        for file in files:
            if file == THEME:
                continue
            for node in nodes(file):
                name = local_name(node)
                if CONTROL.fullmatch(name):
                    self.assertFalse(OVERRIDES.intersection(node.attrib), file)
                    self.assertFalse(any(local_name(child) in {f"{name}.{prop}" for prop in OVERRIDES}
                                         for child in node), file)
                if name == "ControlTheme":
                    self.assertNotRegex(node.get("TargetType", ""), CONTROL, str(file))
                if name == "Style" and CONTROL.search(node.get("Selector", "")):
                    self.assertFalse(
                        any(local_name(child) == "Setter" and child.get("Property") in OVERRIDES for child in node), file
                    )

    def test_desktop_subclasses_inherit_the_combo_box_style_keys(self):
        for file in DESKTOP.rglob("*.cs"):
            source = file.read_text(encoding="utf-8-sig")
            self.assertNotRegex(source, r"\bItemContainerTheme(?:\s*=|Property\b)", str(file))
            for subclass, base, body in DERIVED.findall(source):
                self.assertIn(f"StyleKeyOverride => typeof({base});", body, f"{file}: {subclass}")


if __name__ == "__main__":
    unittest.main()
