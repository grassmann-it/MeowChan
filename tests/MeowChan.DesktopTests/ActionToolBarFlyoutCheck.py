import re
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path


DESKTOP = Path(__file__).resolve().parents[2] / "Desktop"
DESKTOP_NS = "{clr-namespace:MeowChan.Desktop}"
AVALONIA_NS = "{https://github.com/avaloniaui}"
XAML_NAME = "{http://schemas.microsoft.com/winfx/2006/xaml}Name"

# Primary activation of these items opens a popup constructed in code.
CLICK_FLYOUTS = {
    "ArchiveEditRatingButton",
    "ArchiveMediaColumnsButton",
    "ArchiveMediaSelectionTag",
    "ArchiveReaderPageMenu",
    "ArchiveThreadColumnsButton",
    "ArchiveThreadMediaMenuButton",
    "ReaderSettingsOpen",
    "ReaderThreadDayOpen",
    "ReaderThreadInfoOpen",
    "ReaderThreadOpen",
    "_groupManage",
}
MORE_ITEMS = {"ArchiveReaderPageMenu"}


def local_name(element):
    return element.tag.rsplit("}", 1)[-1]


class ActionToolBarFlyoutCheck(unittest.TestCase):
    def test_every_toolbar_definition_follows_flyout_chevron_rule(self):
        source = [path.read_text(encoding="utf-8") for path in DESKTOP.rglob("*.cs")]
        definitions = {}
        toolbars = set()
        for path in DESKTOP.rglob("*.axaml"):
            markup = path.read_text(encoding="utf-8")
            if "ActionToolBar" not in markup:
                continue
            for bar in ET.fromstring(markup).iter(DESKTOP_NS + "ActionToolBar"):
                toolbars.add(bar.attrib[XAML_NAME])
                for item in bar:
                    if "." in local_name(item):
                        continue
                    name = item.attrib[XAML_NAME]
                    native_flyout = (
                        local_name(item) in {"ComboBox", "HelpButton"}
                        or any(local_name(child) in {"Button.Flyout", "SplitButton.Flyout", "FlyoutBase.AttachedFlyout"} for child in item)
                        or any(key.rsplit("}", 1)[-1] in {"Flyout", "FlyoutBase.AttachedFlyout"} for key in item.attrib)
                    )
                    definitions[name] = native_flyout

        for code in source:
            if "ActionToolBar" in code:
                toolbars.update(re.findall(r"\bActionToolBar\s+(_\w+)\s*=\s*new\b", code))
        all_code = "\n".join(code for code in source if any(
            marker in code for marker in ("PopupToggle.", "SetOpensFlyout(", "HelpButton", '"more-horizontal"')
        ))
        help_buttons = set(re.findall(r"\bHelpButton\s+(_\w+)\b", all_code))
        for code in source:
            if ".Items.Add(" not in code and ".Items.Insert(" not in code:
                continue
            for bar, item in re.findall(r"\b(\w+)\.Items\.(?:Add|Insert)\([^\n]*?\b(\w+)\);", code):
                if bar not in toolbars:
                    continue
                arrays = re.findall(rf"foreach\s*\(\w+\s+{item}\s+in\s+new[^{{]+{{([^}}]+)}}\)", code)
                items = [name.strip() for array in arrays for name in array.split(",")] if arrays else [item]
                for name in items:
                    definitions[name] = name in help_buttons

        self.assertTrue(toolbars)
        self.assertLessEqual(CLICK_FLYOUTS | MORE_ITEMS, definitions.keys())
        self.assertNotIn("item", definitions)
        declared_click_flyouts = set(re.findall(
            r"\b(?:PopupToggle\.Prepare|ActionToolBar\.SetOpensFlyout)\(\s*(\w+)\s*[,)]", all_code
        ))
        for entries in re.findall(
            r"foreach\s*\(Button\s+(\w+)\s+in\s+new\[\]\s*\{([^}]+)\}\)\s*\{\s*PopupToggle\.Prepare\(\1",
            all_code,
        ):
            declared_click_flyouts.update(name.strip() for name in entries[1].split(","))
        for _, name in re.findall(
            r"\bButton\s+(\w+)\s*=\s*(\w+)\s*;\s*PopupToggle\.Prepare\(\1\)", all_code
        ):
            declared_click_flyouts.add(name)
        declared_click_flyouts.intersection_update(definitions)

        self.assertEqual(CLICK_FLYOUTS, declared_click_flyouts)
        more_buttons = set(re.findall(r'\b(\w+)\s*,\s*"more-horizontal"', all_code))
        for name, native in definitions.items():
            with self.subTest(item=name):
                has_flyout = native or name in CLICK_FLYOUTS
                content_is_more = name in more_buttons
                self.assertEqual(name in MORE_ITEMS, content_is_more)
                self.assertEqual(has_flyout and name not in MORE_ITEMS,
                                 (native or name in declared_click_flyouts) and not content_is_more)

        model = (DESKTOP / "ActionToolBar.Flyouts.cs").read_text(encoding="utf-8")
        for flyout_source in ("GetOpensFlyout(item)", "GetAttachedFlyout(item)", "Button { Flyout: not null }",
                              "SplitButton { Flyout: not null }", "or ComboBox"):
            self.assertIn(flyout_source, model)
        self.assertRegex(model, r"ShowsFlyoutChevron\(Control item\) => HasFlyout\(item\)\s+&& .* !IsMore\(button\)")
        chrome = (DESKTOP / "ActionToolBar.cs").read_text(encoding="utf-8")
        self.assertIn("More.Content = WorkspaceIcons.Create(WorkspaceIcons.More)", chrome)

    def test_themes_render_the_shared_glyph_in_the_flyout_segment(self):
        themes = DESKTOP / "Theming" / "Controls"
        button = ET.parse(themes / "Button.axaml")
        self.assertIn("FlyoutButtonPresenter", {local_name(element) for element in button.iter()})
        flyout_themes = ET.parse(themes / "FlyoutButtons.axaml")
        dropdown = next(theme for theme in button.iter(AVALONIA_NS + "ControlTheme")
                        if theme.get("TargetType") == "DropDownButton")
        split = flyout_themes.find(AVALONIA_NS + "ControlTheme")
        self.assertEqual("DropDownButton", dropdown.get("TargetType"))
        self.assertEqual("{StaticResource {x:Type Button}}", dropdown.get("BasedOn"))
        secondary = next(element for element in split.iter() if element.get("Name") == "PART_SecondaryButton")
        self.assertIn("TemplateBinding Flyout", secondary.attrib["IsVisible"])
        self.assertEqual("{DynamicResource Workspace.Size.SplitMenu}", secondary.get("Width"))
        self.assertEqual("IconGlyph", local_name(secondary[0]))

        presenter = (DESKTOP / "Controls" / "FlyoutButtonPresenter.cs").read_text(encoding="utf-8")
        self.assertIn("ActionToolBar.ShowsFlyoutChevron(button)", presenter)
        self.assertIn("WorkspaceIcons.CreateChevron()", presenter)
        self.assertIn("_compact ? WorkspaceMetrics.ChevronCompact : WorkspaceMetrics.ChevronNormal", presenter)


if __name__ == "__main__":
    unittest.main()
