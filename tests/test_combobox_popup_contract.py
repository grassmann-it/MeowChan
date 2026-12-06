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

    def test_download_status_flyout_shares_the_dropdown_row_and_frame(self):
        markup = {node.get(XAML_KEY): node for node in nodes(THEME) if node.get(XAML_KEY)}
        combo = markup["{x:Type ComboBox}"]
        flyout = markup["Workspace.ChoiceFlyout"]
        for surface in (combo, flyout):
            self.assertTrue(any(local_name(node) == "Border" and node.get("Theme") == "{StaticResource Workspace.ChoicePopupFrame}"
                                for node in surface.iter()))

        combo_row = markup["Workspace.ComboBoxItem"]
        filter_row = markup["Workspace.FilterChoice"]
        for row in (combo_row, filter_row):
            self.assertEqual("{StaticResource Workspace.ChoicePopupRow}", row.get("BasedOn"))
            self.assertTrue(any(node.get("Property") == "Template" and node.get("Value") == "{StaticResource Workspace.ChoicePopupRowTemplate}"
                                for node in row))

        count = next(node for node in markup["Workspace.CountedPopupOption"].iter() if node.get("Text") == "{Binding Count}")
        self.assertEqual("1", count.get("Grid.Column"))
        self.assertEqual("Right", count.get("TextAlignment"))
        self.assertIn("tnum", count.get("Classes", "").split())

        xaml_name = "{http://schemas.microsoft.com/winfx/2006/xaml}Name"
        button = next(node for node in nodes(DESKTOP / "Shell/MainWindow.axaml") if node.get(xaml_name) == "DownloadFilterButton")
        popup = next(node for node in button.iter() if local_name(node) == "Flyout")
        self.assertEqual("{StaticResource Workspace.ChoiceFlyout}", popup.get("FlyoutPresenterTheme"))
        status_rows, = popup
        self.assertEqual("StackPanel", local_name(status_rows))
        self.assertEqual(["RadioButton"] * 4, [local_name(row) for row in status_rows])
        self.assertTrue(all(row.get("Theme") == "{StaticResource Workspace.FilterChoice}" for row in status_rows))

    def test_desktop_subclasses_inherit_the_combo_box_style_keys(self):
        for file in DESKTOP.rglob("*.cs"):
            source = file.read_text(encoding="utf-8-sig")
            self.assertNotRegex(source, r"\bItemContainerTheme(?:\s*=|Property\b)", str(file))
            for subclass, base, body in DERIVED.findall(source):
                self.assertIn(f"StyleKeyOverride => typeof({base});", body, f"{file}: {subclass}")


if __name__ == "__main__":
    unittest.main()
