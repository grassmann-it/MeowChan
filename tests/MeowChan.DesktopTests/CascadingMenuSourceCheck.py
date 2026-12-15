import json
import re
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path


DESKTOP = Path(__file__).resolve().parents[2] / "Desktop"
CHOICES = {"ComboBox", "DropDownButton", "SplitButton", "SplitMenuButton", "PrefixedComboBox"}
MENUS = {"ContextMenu", "MenuFlyout", "Menu", "Popup"}
XAML_NAME = "{http://schemas.microsoft.com/winfx/2006/xaml}Name"


def paths(element, ancestors=()):
    tag = element.tag.rsplit("}", 1)[-1]
    yield element, tag, ancestors
    for child in element:
        yield from paths(child, (*ancestors, tag))


class CascadingMenuSourceCheck(unittest.TestCase):
    def test_xaml_menus_have_no_embedded_dropdown_controls(self):
        found = []
        for path in DESKTOP.rglob("*.axaml"):
            for element, tag, ancestors in paths(ET.parse(path).getroot()):
                if tag in CHOICES and MENUS.intersection(ancestors):
                    found.append((path.relative_to(DESKTOP), tag, element.get(XAML_NAME)))
        self.assertEqual([], found)

    def test_all_toolbar_dropdowns_have_an_overflow_menu_presentation(self):
        sources = "\n".join(path.read_text(encoding="utf-8") for path in DESKTOP.rglob("*.cs"))
        registered = set(re.findall(r"\.UseOverflow(?:Choices|Submenu)\(\s*(\w+),", sources))
        for path in DESKTOP.rglob("*.axaml"):
            for element, tag, ancestors in paths(ET.parse(path).getroot()):
                if tag in CHOICES and "ActionToolBar" in ancestors:
                    with self.subTest(path=path.name, name=element.get(XAML_NAME)):
                        self.assertIn(element.get(XAML_NAME), registered)
        self.assertLessEqual({
            "ArchiveVersionScope", "ArchiveThreadMediaMenuButton", "ArchiveRatingFilter",
            "ArchiveMediaSort", "ArchiveMediaColumnsButton", "ArchiveThreadColumnsButton",
            "ArchiveSavedSearches", "ReaderThreadOpen", "ArchiveReaderPageMenu", "_groupManage",
        }, registered)

    def test_gallery_menu_choices_use_the_shared_cascade(self):
        for name, fields in {
            "Background": ["_backgroundPicker"],
            "Playback": ["_playbackMode", "_videoRule"],
            "SlideshowPresentation": ["_slideshowOrderInput"],
        }.items():
            source = (DESKTOP / f"GalleryViewer.{name}.cs").read_text(encoding="utf-8")
            for field in fields:
                self.assertRegex(source, rf"\bCascadingMenu\s+{field}\s*=")
            self.assertNotRegex(source, r"\b(?:" + "|".join(sorted(CHOICES)) + r")\b")

    def test_version_scope_title_is_in_every_language(self):
        localization = DESKTOP / "Localization"
        key = "gallery.versionScope"
        self.assertRegex((localization / "ArchiveCatalog.cs").read_text(encoding="utf-8"),
                         rf'\("{re.escape(key)}", "[^"]+", "[^"]+"\)')
        packs = sorted((localization / "Packs").glob("*.json"))
        self.assertEqual(10, len(packs))
        for path in packs:
            with self.subTest(language=path.stem):
                strings = json.loads(path.read_text(encoding="utf-8"))["strings"]
                self.assertTrue(strings[key].strip())


if __name__ == "__main__":
    unittest.main()
