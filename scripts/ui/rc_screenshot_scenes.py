"""Scene actions and acceptance checks for the Linux RC screenshot runner."""
import ctypes
from dataclasses import dataclass
from io import BytesIO
from pathlib import Path
import json
import re
import subprocess
import time


class CaptureError(RuntimeError):
    pass


def identity(value):
    return {"id": value}


def name(value, within=None):
    return {"name": value} | ({"within": within} if within else {})


def contains(value, within=None):
    return {"contains": value} | ({"within": within} if within else {})


def command(*args, binary=False):
    return subprocess.check_output(args, timeout=8, text=not binary)


def client_geometry(window):
    # XGetGeometry reports a position relative to the WM frame. Translate the
    # client origin to the root for comparison with AT-SPI screen coordinates.
    x11 = ctypes.CDLL("libX11.so.6")
    display_type, xid = ctypes.c_void_p, ctypes.c_ulong
    int_ref, uint_ref = ctypes.POINTER(ctypes.c_int), ctypes.POINTER(ctypes.c_uint)
    x11.XOpenDisplay.argtypes, x11.XOpenDisplay.restype = [ctypes.c_char_p], display_type
    x11.XCloseDisplay.argtypes = [display_type]
    x11.XGetGeometry.argtypes = [display_type, xid, ctypes.POINTER(xid), int_ref, int_ref,
                                uint_ref, uint_ref, uint_ref, uint_ref]
    x11.XTranslateCoordinates.argtypes = [display_type, xid, xid, ctypes.c_int, ctypes.c_int,
                                         int_ref, int_ref, ctypes.POINTER(xid)]
    display = x11.XOpenDisplay(None)
    if not display:
        raise CaptureError("Private X11 display did not open")
    try:
        root, child = xid(), xid()
        explicit_x, explicit_y = ctypes.c_int(), ctypes.c_int()
        width, height, border, depth = (ctypes.c_uint() for _ in range(4))
        pointers = map(ctypes.byref, (root, explicit_x, explicit_y, width, height, border, depth))
        if not x11.XGetGeometry(display, int(window), *pointers) or not x11.XTranslateCoordinates(
                display, int(window), root, 0, 0, ctypes.byref(explicit_x), ctypes.byref(explicit_y), ctypes.byref(child)):
            raise CaptureError("Could not read the app's client geometry")
        return explicit_x.value, explicit_y.value, width.value, height.value
    finally:
        x11.XCloseDisplay(display)


@dataclass
class Control:
    node: object
    id: str
    name: str
    role: str
    ancestors: tuple
    parent: object

    def text(self):
        from gi.repository import GLib

        parts = [self.name]
        for getter in (self.node.get_description, self.node.get_help_text):
            try:
                parts.append(getter())
            except GLib.Error:
                continue
        if any(interface.endswith("Text") for interface in (self.node.get_interfaces() or ())):
            try:
                parts.append(self.node.get_text(0, -1))
            except GLib.Error:
                pass
        return " ".join(dict.fromkeys(part for part in parts if part))

    def box(self):
        box = self.node.get_extents(0)  # AT-SPI screen coordinates.
        return box.x, box.y, box.width, box.height

    def state(self, kind):
        from gi.repository import Atspi
        return self.node.get_state_set().contains(getattr(Atspi.StateType, kind))

    def matches(self, selector):
        if not selector or selector.keys() - {"id", "name", "contains", "role", "within"}:
            raise CaptureError(f"Unrecognized accessible selector: {selector}")
        return (
            ("id" not in selector or self.id == selector["id"])
            and ("name" not in selector or self.name == selector["name"])
            and ("role" not in selector or self.role.replace("push button", "button")
                 == selector["role"].replace("push button", "button"))
            and ("within" not in selector or selector["within"] in self.ancestors)
            and ("contains" not in selector or selector["contains"].casefold() in self.text().casefold())
        )


class Tour:
    def __init__(self, scene, data, app, timeout):
        import gi
        gi.require_version("Atspi", "2.0")
        from gi.repository import Atspi, GLib

        Atspi.set_timeout(1200, 1200)
        self.atspi = Atspi
        self.glib = GLib
        self.scene = scene
        self.data = data
        self.app = app
        self.deadline = time.monotonic() + timeout - 8
        self.window = None
        self.events = []
        self.last_tree = []

    def wait(self, label, check):
        from gi.repository import GLib

        deadline = min(self.deadline, time.monotonic() + 16)
        while time.monotonic() < deadline and self.app.poll() is None:
            while self.glib.MainContext.default().pending():
                self.glib.MainContext.default().iteration(False)
            try:
                result = check()
                if result:
                    return result
            except (GLib.Error, subprocess.CalledProcessError):
                # Avalonia replaces automation peers during a view change.
                pass
            time.sleep(0.13)
        raise CaptureError(f"Timed out: {label}")

    def tree(self):
        root = self.atspi.get_desktop(0)
        nodes = []

        # Only the process started in this scene may supply evidence or targets.
        def visit(node, ancestors=(), parent=None):
            identifier = node.get_accessible_id() or ""
            label = node.get_name() or ""
            item = Control(node, identifier, label, node.get_role_name(), ancestors, parent)
            nodes.append(item)
            scope = (*ancestors, identifier, label)
            for index in range(node.get_child_count()):
                child = node.get_child_at_index(index)
                if child is not None:
                    visit(child, scope, item)

        for index in range(root.get_child_count()):
            app = root.get_child_at_index(index)
            if app is not None and app.get_process_id() == self.app.pid:
                visit(app)
        self.last_tree = nodes
        return nodes

    def find(self, key, default, *, optional=False, parent=None, state=None, scroll=None):
        selector = self.data.get("selectors", {}).get(key, default)
        if isinstance(selector, str):
            selector = identity(selector)
        alternatives = selector if isinstance(selector, list) else [selector]

        def search():
            nodes = self.tree()
            for match in alternatives:
                candidates = [node for node in nodes if (not parent or self.has_ancestor(node, parent))
                              and node.matches(match)
                              and (not state or node.state(state)) and self.visible(node)]
                if len(candidates) == 1:
                    return candidates[0]
                if len(candidates) > 1:
                    raise CaptureError(f"Ambiguous accessible target {key}: {match}")
            return None

        if optional:
            return search()
        if scroll:
            match = search()
            if match is not None:
                return match
            point = self.find(key + "Scroll", scroll)
            for _ in range(10):
                match = search()
                if match is not None:
                    return match
                self.click_at(point, "click", "4" if self.data.get("scrollUp") else "5", count=3)
                time.sleep(0.2)
        return self.wait(f"{key} {selector}", search)

    @staticmethod
    def has_ancestor(node, parent):
        candidate = node.parent
        while candidate is not None:
            if candidate.node == parent.node:
                return True
            candidate = candidate.parent
        return False

    @staticmethod
    def visible(node):
        if not node.state("SHOWING"):
            return False
        x, y, width, height = node.box()
        return x >= 0 and y >= 0 and width > 1 and height > 1

    def active(self):
        window = command("xdotool", "getactivewindow").strip()
        return window if command("xdotool", "getwindowpid", window).strip() == str(self.app.pid) else None

    def geometry(self):
        return client_geometry(self.window)

    def use_window(self, title):
        def match():
            window = self.active()
            return window if window and re.search(title, command("xdotool", "getwindowname", window), re.I) else None

        self.window = self.wait(f"active MeowChan window /{title}/", match)
        command("xdotool", "windowsize", self.window, *map(str, self.scene.size))
        command("xdotool", "windowmove", self.window, "20", "20")
        self.wait(f"client geometry {self.scene.size}", lambda: self.geometry()[2:] == self.scene.size)
        self.events.append({"windowTitle": command("xdotool", "getwindowname", self.window).strip()})

    def click_at(self, control, *args, count=1):
        # Dialogs and popups can move focus. XTEST may only act while our app owns it.
        self.wait("MeowChan owns the active X11 window", self.active)
        x, y, width, height = control.box()
        if not self.visible(control) or not (0 <= x + width // 2 < 2560 and 0 <= y + height // 2 < 1440):
            raise CaptureError(f"Control has no visible click point: {control.id or control.name}")
        command("xdotool", "mousemove", str(x + width // 2), str(y + height // 2),
                args[0], "--repeat", str(count), *args[1:])
        time.sleep(0.2)

    def click(self, key, default, *, count=1, **options):
        control = self.find(key, default, **options)
        self.click_at(control, "click", "1", count=count)
        self.events.append({"action": key, "id": control.id, "name": control.name})
        return control

    def ensure(self, key, default, checked=True, state="CHECKED", optional=False):
        control = self.find(key, default, optional=optional)
        if control is None:
            return
        if control.state(state) != checked:
            self.click_at(control, "click", "1")

            def updated():
                current = self.find(key, default, optional=True)
                return current is not None and current.state(state) == checked

            self.wait(f"{key} {state}={checked}", updated)
        self.events.append({"check": key, "id": control.id, "state": state, "value": checked})

    def key(self, key):
        self.wait("MeowChan owns the active X11 window", self.active)
        command("xdotool", "key", "--clearmodifiers", key)

    def type(self, key, default, value):
        self.click(key, default)
        self.key("ctrl+a")
        command("xdotool", "type", "--clearmodifiers", "--", value)

    def expect(self, key, default, **options):
        control = self.find(key, default, **options)
        self.events.append({"check": key, "id": control.id, "name": control.name})
        return control

    def nav(self, simple):
        localized = {"Media": "Медиа"} if self.scene.language == "ru" else {}
        target = ("Sources" if simple == "Plugins" else simple) + "NavigationButton"
        self.click("navigation", [identity(target), *[name(localized.get(simple, simple)) | {"role": role}
                                                      for role in ("page tab", "toggle button", "push button")]])

    def park_pointer(self):
        command("xdotool", "mousemove", "2558", "1438")

    def snapshot(self):
        from PIL import Image

        if self.active() != self.window or self.geometry()[2:] != self.scene.size:
            raise CaptureError("Final window is not active or has the wrong geometry")
        frame = Image.open(BytesIO(command("import", "-silent", "-window", self.window, "png:-", binary=True)))
        frame.load()
        if frame.size != self.scene.size:
            raise CaptureError(f"Expected PNG {self.scene.size}, got {frame.size}")
        return frame.convert("RGB")

    def verify_pixels(self):
        from PIL import Image, ImageChops, ImageStat

        references = []
        for entry in self.data["images"]:
            with Image.open(Path("/capture") / entry["file"]) as source:
                image = source.convert("RGB")
            if image.width < 32 or image.height < 32:
                raise CaptureError(f"Reference image is too small: {entry['key']}")
            if max(ImageStat.Stat(image).stddev) < 8:
                raise CaptureError(f"Reference image lacks detail for a render check: {entry['key']}")
            if self.scene.number == "12":
                index = 0 if entry["key"] == "original" else 1
                if list(image.size) != self.data["dimensions"][index]:
                    raise CaptureError(f"Incorrect source dimensions for {entry['key']}: {image.size}")
            references.append((entry, image))

        distances = {}
        last_frame = self.snapshot()
        for _ in range(10):
            if time.monotonic() >= self.deadline:
                break
            self.park_pointer()
            frame = self.snapshot()
            x, y, _, _ = self.geometry()
            boxes = {}
            rows = []
            for entry, reference in references:
                key = entry["key"]
                if "rect" in entry:
                    left, top, width, height = entry["rect"]
                else:
                    node = self.find(key, entry["target"])
                    left, top, width, height = node.box()
                    left, top = left - x, top - y
                if "rect" not in entry and entry.get("fit", "contain") == "contain":
                    scale = min(width / reference.width, height / reference.height)
                    fitted = round(reference.width * scale), round(reference.height * scale)
                    left += (width - fitted[0]) // 2
                    top += (height - fitted[1]) // 2
                    width, height = fitted
                if not (0 <= left < left + width <= frame.width and 0 <= top < top + height <= frame.height
                        and min(width, height) >= 24):
                    raise CaptureError(f"Image bounds outside captured app window: {key}")
                box = (left, top, left + width, top + height)
                if box in boxes.values():
                    raise CaptureError(f"Duplicate image bounds: {key}")
                boxes[key] = box
                if key.startswith("tile") or key.startswith("hit"):
                    rows.append((top, height))
                if entry.get("fit") == "cover":
                    from PIL import ImageOps
                    reference = ImageOps.fit(reference, (width, height))
                actual = frame.crop(box).resize((32, 32), Image.Resampling.BOX)
                expected = reference.resize((32, 32), Image.Resampling.BOX)
                # Compare the center and leave room for a focus/count badge at the edge.
                difference = ImageChops.difference(actual, expected).crop((3, 3, 29, 29))
                distances[key] = round(sum(ImageStat.Stat(difference).mean) / (3 * 255), 3)
            if self.scene.number in ("02", "02-ko", "05", "06") and not any(
                    abs(top - other_top) > min(height, other_height) / 2
                    for top, height in rows for other_top, other_height in rows):
                raise CaptureError("Expected reviewed image tiles across at least two rows")
            if all(distance <= 0.13 for distance in distances.values()) and ImageChops.difference(
                    frame, last_frame).getbbox() is None:
                # The top chrome is expected to be near neutral dark even in photos with white backgrounds.
                if max(ImageStat.Stat(frame.crop((0, 0, frame.width, 16))).median) > 115:
                    raise CaptureError("Top window chrome does not look dark")
                self.events.append({"renderedMediaDifference": distances, "imageRects": boxes})
                return frame
            last_frame = frame
            time.sleep(0.35)
        raise CaptureError(f"Media did not render or the frame did not stabilize: {distances}")

    def save_controls(self):
        from gi.repository import GLib

        rows = []
        for control in self.last_tree:
            try:
                rows.append(dict(id=control.id, name=control.name, role=control.role, parents=control.ancestors,
                                 text=control.text(), rect=control.box(), showing=self.visible(control)))
            except (GLib.Error, AttributeError):
                continue
        Path("/capture/controls.json").write_text(json.dumps(rows, ensure_ascii=False, indent=2) + "\n",
                                                  encoding="utf-8")


def downloads(tour, data):
    source = data["source"]
    narrow = tour.scene.number == "04"
    tiles = tour.scene.number == "05"
    tour.nav("Downloads")
    row = [contains(source["title"], "ThreadsDataGrid") | {"role": "table cell"},
           name(source["title"]), contains(source["title"]) | {"role": "table cell"}]
    tour.click("downloadRow", row)
    tour.ensure("details", identity("DetailsToggleButton"))
    if tiles:
        tour.expect("mediaTab", [identity("InspectorMediaTab"), name("Media") | {"role": "page tab"}],
                    state="SELECTED")
        tile = contains(data["fileLabel"], "Media") | {"role": "list item"}
        tour.click("catTile", tile)
        tour.expect("selectedCatTile", tile, state="SELECTED")
        return

    recent = "Letzte Posts" if narrow else "Recent posts"
    tour.expect("postsTab", [identity("InspectorPostTab"), name("Posts") | {"role": "page tab"}], state="SELECTED")
    post_label = ("Nr. " if narrow else "No. ") + source["post"]
    parent = tour.click("parentPost", [contains(post_label, recent) | {"role": "list item"},
                                       contains(post_label, recent)], scroll=name(recent))
    reply_name = f"Antwort {source['reply']} anzeigen" if narrow else f"Show reply {source['reply']}"
    tour.click("replyButton", name(reply_name), parent=parent)
    tour.park_pointer()
    nested_name = f"Zitierter Post {source['reply']}" if narrow else f"Quoted post {source['reply']}"
    nested = tour.expect("nestedReply", name(nested_name), parent=parent)
    tour.expect("nestedReplyText", contains(source["replyText"]), parent=nested)
    if narrow:
        row_node = tour.expect("downloadRow", row)
        media = tour.expect("splitPane", [identity("InspectorSplitPane"), name("Medien des gewählten Posts")])
        _, row_y, _, row_height = row_node.box()
        list_x, list_y, list_width, _ = tour.expect("postList", [identity("InspectorRecentList"), name(recent)]).box()
        media_x, media_y, width, height = media.box()
        beside_posts = media_x + width <= list_x or list_x + list_width <= media_x
        if (row_y + row_height > min(list_y, media_y) or not beside_posts
                or width < 100 or not 180 <= height <= 440):
            raise CaptureError("Expected the visible RPT row above the lower dock and media beside posts")
        tour.events.append({"mediaSide": "left" if media_x < list_x else "right"})
    else:
        row_node = tour.expect("downloadRow", row)
        posts = tour.expect("postList", [identity("InspectorRecentList"), name(recent)])
        row_x, _, row_width, _ = row_node.box()
        post_x, _, post_width, _ = posts.box()
        if row_x + row_width > post_x or not 540 <= post_width <= 750:
            raise CaptureError("Expected the posts in the approximately 700 px right dock")


def booru(tour, data):
    source = data["source"]
    gallery = tour.scene.number.startswith("02")
    korean = tour.scene.language == "ko"
    tour.nav("Booru")
    tour.expect("workbench", identity("BooruInput"))
    tour.click("sourceTab", contains(source["tab"]) | {"role": "page tab"})
    tour.expect("activeSourceTab", contains(source["tab"]) | {"role": "page tab"}, state="SELECTED")
    tour.expect("query", identity("BooruInput") | {"contains": source["query"]})
    page = f"{source['page']}페이지" if korean else f"Page {source['page']}"
    tour.expect("page", identity("BooruPageNumber") | {"contains": page})
    tour.ensure("details", [identity("BooruMediaToggle"), name("세부 정보" if korean else "Details")])
    if gallery:
        tour.ensure("galleryView", name("갤러리" if korean else "Gallery"))
        posts_label = ("게시물" if korean else "Posts") + f" · {source['total']}"
        tour.ensure("postsDisclosure", [identity("BooruGalleryHitsDisclosure"),
                                        name(posts_label) | {"role": "toggle button"}])
        tour.ensure("postsTiles", [identity("BooruGalleryHitsTiles"),
                                   name("타일" if korean else "Tiles") | {"role": "toggle button"}])
        tile = identity("BooruGalleryHit:" + source["post"])
        tour.click("booruPost", tile, scroll=[identity("BooruGalleryHitsScroll"),
                                            name("이 페이지의 게시물" if korean else "Posts on this page")])
        tour.expect("currentBooruPost", tile | {"contains": "현재" if korean else "Current"})
        tour.expect("booruStage", [identity("BooruGalleryStage"), name(("게시물 #" if korean else "Post #") + source["post"])])
        tour.expect("booruStageImage", identity("BooruGalleryImage"))
        position = (f"이미지 {source['position']}/{source['total']}" if korean
                    else f"Image {source['position']} of {source['total']}")
        tour.expect("position", identity("BooruItemStepperValue") | {"contains": position})
        tour.ensure("info", [identity("BooruMediaInfo"), name("정보" if korean else "Info")])
        tour.ensure("sourceTags", [identity("BooruMediaTagsHeader"), contains("출처 태그" if korean else "Source tags")])
        tour.expect("catTag", [identity("BooruPanelTag:cat"), name("cat")])
        side = tour.expect("sidebar", identity("BooruMediaSidebar"))
        _, _, sidebar_width, _ = side.box()
        if not 480 <= sidebar_width <= 780:
            raise CaptureError("Expected the Booru sidebar to occupy about one third of the frame")
    else:
        tour.expect("alternateSourceTab", contains(source["alternateTab"]) | {"role": "page tab"})
        tour.ensure("gridView", name("Grid"))
        tour.click("booruPost", identity("BooruResult:" + source["post"]))
        tour.expect("postDetails", [identity("BooruMediaTitle") | {"contains": "#" + source["post"]},
                                    name("Post #" + source["post"])])
    # e926's Safe is rendered as the app's normalized General rating.
    rating = "일반" if korean else "General"
    tour.expect("rating", identity("BooruMediaRating") | {"contains": rating})


def media(tour, data):
    tour.nav("Media")
    title = data["fileLabel"]
    grid = identity("MediaGrid")
    number = tour.scene.number
    if number == "06":
        album = data["source"]["album"]
        tour.click("albums", [identity("MediaAlbumsOverflow"), name("Media albums")])
        tour.click("album", name(album, "MediaAlbumsList"))
        tour.click("openAlbum", [identity("MediaAlbumsFilterInMedia"), name("Filter in Media")])
        tour.expect("albumScope", [identity("MediaAlbumScope") | {"contains": album}, name("Leave album filter: " + album)])
        tour.ensure("preview", identity("MediaPanelToggle"), checked=False)
        tour.click("mediaTile", contains(title, "MediaGrid"))
        tour.expect("selectedMediaTile", contains(title, "MediaGrid"), state="SELECTED")
        return

    tour.expect("mediaGrid", grid)
    tour.click("mediaTile", contains(title, "MediaGrid"), count=1 if number == "12" else 2)
    if number == "12":
        tour.click("findSimilar", [identity("MediaSelectionFindSimilar"), contains("Find similar") | {"role": "push button"}])
        row = tour.expect("similarRow", identity("SimilarPhotoRow") | {"contains": data["comparisonFileLabel"]})
        tour.click("compare", identity("SimilarPhotoCompare"), parent=row)
        tour.use_window(data.get("windowTitle", r"Compare"))
        for index, size in enumerate(data["dimensions"], 1):
            tour.expect(f"compareDimensions{index}", contains(f"{size[0]} × {size[1]}"))
        return

    tour.use_window(data.get("windowTitle", r"Gallery|Галерея|MeowChan|oChan"))
    tour.expect("galleryImage", identity("GalleryImage"))
    tour.expect("openedMedia", contains(title))
    if number == "03":
        tour.ensure("viewMode", [identity("GalleryModeView"), name("View")])
        tour.click("fit", [identity("gallery.fit"), name("Fit")])
        tour.ensure("filmstripToggle", [identity("GalleryFilmstripToggle"), name("Filmstrip")])
        tour.expect("filmstrip", contains("Filmstrip,"))
        tour.expect("backToMedia", name("Back to media"))
        tour.expect("activeFilmstripItem", contains(title, "GalleryFilmstrip") | {"role": "list item"})
    else:
        tour.ensure("tagMode", [identity("GalleryModeTag"), name("Теги")])
        tour.expect("tagPanel", identity("GalleryTagPanel"))
        for tag in data["tags"]:
            tour.expect("tag-" + tag, name(tag, "GalleryTagPanel"))
        tour.expect("favorite", name("Убрать из избранного"))
        tour.expect("rating", contains(data["ratingLabel"]))


def plugins(tour, data):
    tour.nav("Plugins")
    tour.click("type", [identity("PluginCategory"), name("Type") | {"role": "combo box"}])
    tour.click("sources", [name("Sources") | {"role": "list item"},
                          name("Sources") | {"role": "menu item"}])
    status = identity("PluginListFilter")
    if "Any status" not in tour.find("status", status).text():
        tour.click("status", status)
        tour.click("anyStatus", name("Any status"))
    tour.ensure("sourceOverview", identity("SourceOverviewDisclosure"), checked=False, optional=True)
    tour.expect("boorusGroup", name("Boorus"))
    source_list = [identity("SourceCards"), name("Sources") | {"role": "list"}]
    selected = tour.click("gelbooru", contains("Gelbooru.com") | {"role": "list item"}, scroll=source_list)
    switch = tour.expect("disabledSwitch", identity("PluginRowSwitch"), parent=selected)
    if switch.state("CHECKED"):
        raise CaptureError("Gelbooru.com must be switched off")
    tour.expect("beta", contains("Beta", "PluginDetailsPane"))
    for source in data["source"]["visibleSources"]:
        tour.expect("source-" + source, contains(source) | {"role": "list item"})


def reader(tour, data):
    source = data["source"]
    tour.nav("Archive")
    tour.click("archiveThread", [contains(source["title"], "ArchiveThreads") | {"role": "list item"},
                                contains(source["title"], "ArchiveThreadTable") | {"role": "table cell"},
                                name(source["title"], "ArchiveThreads")], count=2,
               scroll=[identity("ArchiveThreads"), identity("ArchiveThreadTable")])
    tour.click("find", identity("ReaderFindOpen"))
    tour.type("findInput", identity("ReaderFindQuery"), source["search"])
    tour.key("Return")
    tour.ensure("findResultList", identity("ReaderFindListToggle"))
    tour.click("findResult", contains("Post " + source["reply"], "ReaderFindResults"))
    marker = tour.expect("readerPost", name(f"Copy >>{source['reply']} to quote this post", "ArchivePosts"))
    reply = marker.parent
    while reply is not None and reply.role != "list item":
        reply = reply.parent
    if reply is None:
        raise CaptureError("The matched post is not inside a visible reader card")
    tour.expect("readerSearchHighlight", contains(source["search"]), parent=reply)
    if source["replyText"] != source["search"]:
        tour.expect("readerReplyText", contains(source["replyText"]), parent=reply)
    tour.expect("readerReference", contains(">>" + source["post"]), parent=reply)


def watchers(tour, data):
    source = data["source"]
    tour.nav("Downloads")
    tour.click("watchers", identity("DownloadsBooruWatchersTab"))
    tour.click("watcher", contains(source["query"], "DownloadsWatcherList") | {"role": "list item"})
    tour.ensure("details", identity("DetailsToggleButton"), optional=True)
    tour.expect("watcherSource", contains("AIBooru"))
    tour.expect("paused", contains("Paused"))
    tour.click("findings", contains("Findings") | {"role": "page tab"})
    finding = tour.expect("findingId", contains("#" + source["post"], "DownloadsWatcherFindingGrid"))
    if source["status"] not in finding.text():
        raise CaptureError(f"Finding #{source['post']} did not show {source['status']}")


@dataclass(frozen=True)
class Scene:
    number: str
    title: str
    run: object
    en: str
    de: str
    language: str = "en"
    size: tuple = (1920, 1080)

    def public_info(self):
        return dict(id=self.number, title=self.title, language=self.language, width=self.size[0],
                    height=self.size[1], captions={"en": self.en, "de": self.de})

    def validate(self, data):
        number = self.number[:2]
        source = data["source"]

        def require(condition, detail):
            if not condition:
                raise CaptureError(f"Scene {self.number}: {detail}")

        def keys(obj, fields):
            require(all(obj.get(field) not in ("", None, []) for field in fields.split()), f"Expected fields {fields}")

        list_scenes = ("01", "04", "05", "10")
        keys(source, "title" if number in list_scenes else "label")
        if number in (*list_scenes, "03", "07", "12"):
            keys(source, "board thread post")
            board = "p" if number in ("03", "04", "10") else "an"
            require(source["board"] == board, "Unexpected thread board")
            require(all(re.fullmatch(r"[1-9]\d*", source[key]) for key in ("thread", "post")),
                    "Expected numeric thread and post IDs")
        if number in ("01", "04", "10"):
            keys(source, "reply replyText")
            require(re.fullmatch(r"[1-9]\d*", source["reply"])
                    and source["post"] != source["reply"], "Expected distinct numeric post and reply IDs")
        if number == "10":
            keys(source, "search")
        if number in ("02", "09", "11"):
            keys(source, "post query")
            require(bool(re.fullmatch(r"[1-9]\d*", source["post"])), "Expected a numeric Booru post ID")
            provider, query = {"02": ("Danbooru", "cat rating:g"), "09": ("e926", "cat rating:s"),
                               "11": ("AIBooru", "cat rating:g")}[number]
            require(source["label"] == provider and source["query"] == query, f"Expected {provider}, {query}")
        if number in ("02", "09"):
            keys(source, "tab page")
            require(type(source["page"]) is int and source["page"] > 0, "Invalid page number")
        if number == "02":
            keys(source, "position total")
            require(1 <= source["position"] <= source["total"] <= 20, "Invalid Danbooru page position")
        if number == "09":
            keys(source, "alternateTab")
        if number == "11":
            require(source.get("status") == "Saved", "Expected an AIBooru finding saved locally")
        if number in ("03", "05", "06", "07", "12"):
            keys(data, "fileLabel")
        if number == "06":
            keys(source, "album")
        if number == "07":
            keys(data, "tags ratingLabel")
            require(len(data["tags"]) >= 2, "Two local tags are required")
        if number == "08":
            require(set(source["visibleSources"]) == {"Danbooru", "Gelbooru.com", "e621", "e926", "Konachan", "yande.re"},
                    "The six planned plugin sources are required")
        images = data.get("images", [])
        require(len(images) >= {"01": 1, "02": 5, "03": 3, "04": 1, "05": 4,
                                 "06": 4, "07": 1, "08": 0, "09": 1, "10": 0, "11": 1, "12": 2}[number],
                "Missing approved image references")
        image_keys = {item["key"] for item in images}
        if number in ("02", "05", "06"):
            prefix = "hit" if number == "02" else "tile"
            require(sum(key.startswith(prefix) for key in image_keys) >= 4, f"Expected four '{prefix}…' images")
        if number in ("01", "02", "03", "04", "07", "09"):
            require("stage" in image_keys, "Missing main image reference 'stage'")
        for image in images:
            keys(image, "key file sha256")
            require(("target" in image) != ("rect" in image), "Image needs exactly one target or rect")
            if "rect" in image:
                require(len(image["rect"]) == 4 and all(type(value) is int for value in image["rect"]),
                        "Image rect must be four integer window-relative pixels")
        if number == "12":
            keys(data, "comparisonFileLabel dimensions")
            require(image_keys == {"original", "smaller"} and len(data["dimensions"]) == 2,
                    "Expected the original and smaller image")
            large, small = data["dimensions"]
            require(len(large) == len(small) == 2 and all(abs(old - 2 * new) <= 1 and new > 0
                                                          for old, new in zip(large, small)),
                    "Expected two original dimensions and two half-size dimensions")


def run_scene(scene, data, app, timeout):
    tour = Tour(scene, data, app, timeout)
    try:
        if scene.language == "ko" and "Noto Sans CJK KR" not in command(
                "fc-match", "-f", "%{family}", "Noto Sans CJK KR:lang=ko"):
            raise CaptureError("Install Noto Sans CJK KR for this scene")
        tour.use_window(r"MeowChan|oChan")
        # No missing-image placeholders or wrong scene states are exported as PNGs.
        scene.run(tour, data)
        tour.park_pointer()
        frame = tour.verify_pixels()
        frame.save("/capture/frame.png", format="PNG", optimize=True)
        return {"status": "captured", "checks": tour.events}
    except (CaptureError, OSError, ValueError, subprocess.SubprocessError) as error:
        tour.save_controls()
        return {"status": "needs-repeat", "reason": str(error), "checks": tour.events}


SCENES = {scene.number: scene for scene in [
    Scene("01", "Inline reply under a cat photo", downloads,
          "Read the reply right below the cat photo, without leaving Downloads.",
          "Die Antwort steht direkt unter dem Katzenfoto in der Downloadliste."),
    Scene("02", "Danbooru gallery and source tags", booru,
          "One Danbooru post up close, with its source tags and the rest of the page beside it.",
          "Ein Danbooru-Bild in Großansicht. Daneben stehen seine Quell-Tags und die übrigen Treffer der Seite."),
    Scene("02-ko", "Danbooru gallery and source tags (Korean)", booru,
          "One Danbooru post up close, with its source tags and the rest of the page beside it.",
          "Ein Danbooru-Bild in Großansicht. Daneben stehen seine Quell-Tags und die übrigen Treffer der Seite.", "ko"),
    Scene("03", "RPT photo and filmstrip", media,
          "Open a photo from Media and browse the saved shots in the filmstrip.",
          "Ein Foto aus der Medienseite öffnen und im Filmstreifen durch die gespeicherten Aufnahmen blättern."),
    Scene("04", "RPT reply in the bottom dock", downloads,
          "At 900 pixels wide, the photo and its replies sit below the download list.",
          "Bei 900 Pixeln Breite stehen Foto und Antworten unter der Downloadliste.", "de", (900, 920)),
    Scene("05", "Download details media grid", downloads,
          "The Media tab gathers the photos from this cat thread in one grid.",
          "Der Medien-Reiter zeigt die Fotos dieses Katzenthreads in einem Raster."),
    Scene("06", "Cats and cameras album", media,
          "One local album brings together cat photos and shots from the photography board.",
          "Ein lokales Album vereint Katzenbilder und Aufnahmen vom Fotografie-Board."),
    Scene("07", "Gallery tagging and favorite", media,
          "Tag a cat portrait and mark it as a favorite while it stays in view.",
          "Das Katzenporträt bleibt beim Taggen und Favorisieren im Blick.", "ru"),
    Scene("08", "Booru sources in Plugins", plugins,
          "Browse Booru sources and check the support level for each one.",
          "Die Quellenliste zeigt, welche Boorus verfügbar sind und welchen Reifestand sie haben."),
    Scene("09", "e926 safe cat search", booru,
          "A safe-rated cat search on e926 opens in its own tab.",
          "Die Safe-Katzensuche auf e926 hat ihren eigenen Reiter."),
    Scene("10", "RPT critique in the archive reader", reader,
          "A word from the critique leads back to the reply about the night photo.",
          "Ein Wort aus der Fotokritik führt zurück zur Antwort auf die Nachtaufnahme."),
    Scene("11", "AIBooru watcher findings", watchers,
          "Revisit the cat posts found by an AIBooru watcher.",
          "Die Suchbeobachtung zeigt die auf AIBooru gefundenen Katzenbilder."),
    Scene("12", "Similar photos comparison", media,
          "Compare two sizes of the same cat photo side by side.",
          "Dasselbe Katzenfoto in zwei Auflösungen direkt nebeneinander vergleichen."),
]}
