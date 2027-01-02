(function () {
    if (window.nsapp)
        return;

    function frames(error, file, line, column) {
        var text = error && typeof error.stack === "string" ? error.stack : "";
        var kept = text.split("\n")
            .filter(function (row) { return /^\s*at\s/.test(row) || /@.*:\d+:\d+\s*$/.test(row); })
            .join("\n");

        if (!kept && file) {
            kept = "at " + file + ":" + (line || 0) + ":" + (column || 0);
        }

        return kept.replace(/[?#][^\s):]*/g, "").slice(0, 4000);
    }

    // The page's own uncaught errors, reported through the same message the WebAssembly logger
    // sends (Telemetry.Browser.ReportBrowserErrors, api/telemetry/browser-errors): what the
    // server's telemetry receives is the error's type and frames, never its message, which is
    // free to quote what the person typed, and never a URL's query or fragment. A failed post is
    // dropped: a page that cannot reach the server has nowhere to say so.
    var flushErrors = (function () {
        var url = new URL("api/telemetry/browser-errors", document.baseURI).href;
        var session = window.crypto && crypto.randomUUID
            ? crypto.randomUUID()
            : "00000000-0000-4000-8000-" + (Date.now().toString(16) + "000000000000").slice(0, 12);
        var pending = [];
        var timer = null;
        var sent = 0;
        var perPage = 20;
        var leaving = false;
        var recovering = false;

        function name(value) {
            return String(value || "").replace(/[^A-Za-z0-9_.`+<>\-]/g, "_").slice(0, 200);
        }

        function flush() {
            timer = null;

            if (pending.length === 0)
                return;

            var errors = pending.splice(0, 10).map(function (error) {
                return { source: error.source, category: error.category, type: error.type, stack: error.stack };
            });
            var body = JSON.stringify({ session: session, page: location.href.split(/[?#]/)[0].slice(0, 200), errors: errors });

            try {
                fetch(url, { method: "POST", keepalive: true, credentials: "same-origin", headers: { "Content-Type": "application/json" }, body: body })
                    .catch(function () { });
            } catch (e) { }

            if (pending.length > 0)
                timer = setTimeout(flush, 5000);
        }

        // A first frame, the one that threw, that names no script URL is a script injected into
        // the page (an automation's evaluate, an extension's), not one it loaded, even when a frame
        // below names the page that called what it wrapped; the server drops it too.
        function report(source, type, stack, boot) {
            if (recovering && boot)
                return;

            if (sent >= perPage || (stack && !/https?:\/\//i.test(stack.split("\n").filter(function (row) { return row.trim(); })[0])))
                return;

            sent++;
            pending.push({ source: source, category: "Script", type: name(type) || "Error", stack: stack, boot: boot });

            if (leaving)
                drain();
            else if (!timer)
                timer = setTimeout(flush, 1000);
        }

        function drain() {
            clearTimeout(timer);

            while (pending.length > 0) {
                flush();
                clearTimeout(timer);
            }

            timer = null;
        }

        window.addEventListener("error", function (e) {
            if (!e.error && !e.filename)
                return;

            report("Window", e.error && e.error.name, frames(e.error, e.filename, e.lineno, e.colno));
        });

        window.addEventListener("unhandledrejection", function (e) {
            var reason = e.reason;

            // What a boot's failed downloads leave: the failures themselves and Blazor's failed
            // start. Held apart so a boot the fresh load cures can drop them.
            var boot = isDownloadFailure(reason) || isFailedStart(reason);

            report("Promise", reason && reason.name ? reason.name : "UnhandledRejection", frames(reason), boot);
        });

        // Posts everything held now and each error after it at once, for a page about to leave:
        // the document keeps running until the navigation commits, and keepalive carries each post
        // past the unload.
        var leave = function () {
            leaving = true;
            drain();
        };

        leave.recover = function () {
            recovering = true;
            pending = pending.filter(function (error) { return !error.boot; });
        };

        return leave;
    })();

    let ready = false;
    let lastDetail = null;
    const freshLoadKey = "nsapp:fresh-load";

    function appReady(detail) {
        if (ready)
            return;

        ready = true;
        lastDetail = detail ?? null;

        try {
            sessionStorage.removeItem(freshLoadKey);
        } catch (e) { }

        window.dispatchEvent(new CustomEvent("nsapp:app-ready", { detail: lastDetail }));
    }

    function onAppReady(handler, options) {
        if (ready) {
            handler(lastDetail);
            return () => { };
        }

        const listener = e => handler(e.detail);
        window.addEventListener("nsapp:app-ready", listener, options);
        return () => window.removeEventListener("nsapp:app-ready", listener, options);
    }

    // Whether this browser can start the WebAssembly runtime: the runtime's startup asserts
    // WebAssembly SIMD and the final (exnref) exception handling, and these are the two probes its
    // own loader (_framework/dotnet.js) answers them with, byte for byte. A browser either one
    // fails would die on that assert, so it is never handed the runtime. The runtime asks them
    // again as it starts, while it compiles dotnet.native.wasm, and a browser can answer no then:
    // that start dies on the assert, which isBootFailure counts as the boot failing.
    function canBoot() {
        try {
            const simd = new Uint8Array([0, 97, 115, 109, 1, 0, 0, 0, 1, 5, 1, 96, 0, 1, 123, 3, 2, 1, 0, 10, 10, 1, 8, 0, 65, 0, 253, 15, 253, 98, 11]);
            const exceptions = Uint8Array.from(atob("AGFzbQEAAAABBAFgAAADAgEAChABDgACaR9AAQMAAAsACxoL"), c => c.codePointAt(0));

            return WebAssembly.validate(simd) && !!new WebAssembly.Module(exceptions);
        } catch (e) {
            return false;
        }
    }

    let refused = false;

    function refuseBoot() {
        if (refused)
            return;

        refused = true;

        window.dispatchEvent(new CustomEvent("nsapp:boot-refused"));
    }

    function onBootRefused(handler) {
        if (refused) {
            handler();
            return;
        }

        window.addEventListener("nsapp:boot-refused", () => handler(), { once: true });
    }

    // Blazor starts the WebAssembly runtime without awaiting it, so a boot that fails reaches the
    // page only as an unhandled rejection. Before the app answers, one that is a WebAssembly error,
    // the loader's failed download of a framework file, the runtime's startup assert on a
    // WebAssembly feature, or Blazor's own failed start is the boot failing. The rejection is
    // only observed, never handled: the reporter above still sends it, unless
    // the fresh load answers it. Its message is read here to recognise it and never leaves the page.
    //
    // A failed download is the one failure a fresh document can cure: a document a retired
    // release rendered names that release's fingerprinted files, which the current one answers
    // with 404, and the document itself is sent no-cache; a connection that broke gets a second
    // try. So that failure loads the document afresh, once per tab until a boot succeeds, without
    // posting what the boot met; a second one is said on the splash like every other failure, and
    // posted.
    let bootFailed = false;

    function isBootFailure(reason) {
        return isWebAssemblyError(reason) || isDownloadFailure(reason) || isFailedStart(reason)
            || /^Assert failed: This browser\/engine doesn't support WASM /.test(messageOf(reason));
    }

    function messageOf(reason) {
        return reason && typeof reason.message === "string" ? reason.message : "";
    }

    function isWebAssemblyError(reason) {
        return typeof WebAssembly === "object" && (reason instanceof WebAssembly.CompileError
            || reason instanceof WebAssembly.LinkError || reason instanceof WebAssembly.RuntimeError);
    }

    function isFailedStart(reason) {
        return /^Failed to start platform\./.test(messageOf(reason));
    }

    // The loader's own Error names the file. The browser's TypeError for a request that fails, or
    // for a body that breaks while the runtime compiles, may name none: its frames say it, and with
    // no frame either, Chromium's own message that the network cut the compile.
    function isDownloadFailure(reason) {
        if (isWebAssemblyError(reason))
            return false;

        return /\/_framework\//.test(messageOf(reason))
            || !!reason && reason.name === "TypeError" && (isFramedInLoader(reason) || isCutCompile(reason));
    }

    function isCutCompile(error) {
        return scriptRows(error).length === 0
            && /^WebAssembly compilation aborted: Network error/.test(messageOf(error));
    }

    // A row for the browser's own function or a Promise.all names no script and decides nothing.
    function scriptRows(error) {
        return frames(error).split("\n")
            .filter(row => row && !/\((?:<anonymous>|index \d+)\)\s*$/.test(row));
    }

    // Every frame in _framework/dotnet.js or dotnet.<fingerprint>.js. dotnet.runtime.js and
    // dotnet.native.js sit beside it and run the app's code, so their frames are not the loader's.
    function isFramedInLoader(error) {
        const rows = scriptRows(error);

        return rows.length > 0 && rows.every(row =>
            /\/_framework\/dotnet(?:\.(?!(?:runtime|native|diagnostics)\.)[^\s\/.:()]+)?\.js:\d+:\d+\)?\s*$/.test(row));
    }

    function loadAfresh() {
        try {
            if (sessionStorage.getItem(freshLoadKey))
                return false;

            sessionStorage.setItem(freshLoadKey, "1");
        } catch (e) {
            return false;
        }

        // The boot failure the fresh load answers is handled, not posted; anything else waiting is.
        flushErrors.recover();
        flushErrors();
        location.reload();
        return true;
    }

    window.addEventListener("unhandledrejection", function (e) {
        if (ready || bootFailed || !isBootFailure(e.reason))
            return;

        bootFailed = true;

        if (isDownloadFailure(e.reason) && loadAfresh())
            return;

        window.dispatchEvent(new CustomEvent("nsapp:boot-failed"));
    });

    function onBootFailed(handler) {
        if (bootFailed) {
            handler();
            return () => { };
        }

        window.addEventListener("nsapp:boot-failed", handler, { once: true });
        return () => window.removeEventListener("nsapp:boot-failed", handler);
    }

    // Scrolls a scroll box so the given fraction of its content sits at `bias` of its visible
    // height from the top -- how a day view opens on "now" (bias .5, centred) or on the hour
    // it is framed at (bias 0, at the top) without the C# side ever knowing how tall an hour
    // is. The target is an element or a selector: a component with an @ref hands the element
    // it already holds, a page that only knows its own class hands the class.
    // What a box pins above its content is marked data-ns-pinned: it takes room in the box and in
    // what the box scrolls, and is no part of either for the fraction.
    function scrollToFraction(target, fraction, bias) {
        var el = typeof target === "string" ? document.querySelector(target) : target;
        if (!el)
            return;
        var mark = el.querySelector("[data-ns-pinned]");
        var pinned = mark ? mark.offsetHeight : 0;
        var top = fraction * (el.scrollHeight - pinned) - (el.clientHeight - pinned) * (bias ?? 0.3);
        el.scrollTop = Math.max(0, top);
    }

    // Where inside an element a pointer landed, 0 at its top edge and 1 at its bottom -- the
    // read half of the same trade scrollToFraction makes, since how tall an element is on this
    // screen is the one thing the C# side cannot answer. An element with no height, or one that
    // is not there any more by the time the click is handled, answers 0: the top of it.
    function fractionAt(target, clientY) {
        var el = typeof target === "string" ? document.querySelector(target) : target;
        if (!el)
            return 0;
        var rect = el.getBoundingClientRect();
        if (!(rect.height > 0))
            return 0;
        return Math.min(1, Math.max(0, (clientY - rect.top) / rect.height));
    }

    // fractionAt's other axis, read in the element's own direction: 0 at its inline start, so a
    // right-to-left timeline counts its days from the right as its grid lays them.
    function fractionAcross(target, clientX) {
        var el = typeof target === "string" ? document.querySelector(target) : target;
        if (!el)
            return 0;
        var rect = el.getBoundingClientRect();
        if (!(rect.width > 0))
            return 0;
        var fraction = Math.min(1, Math.max(0, (clientX - rect.left) / rect.width));
        return getComputedStyle(el).direction === "rtl" ? 1 - fraction : fraction;
    }

    // A timeline is as tall as its rows up to the room its surface has left, and opens on today's
    // line. Both are read here: how much of a panel its title bar, tabs, filters and footer take
    // is the browser's answer, and so is when a timeline drawn in a closed tab first has a size.
    //
    // The room is measured by making the timeline's seat taller than any surface: the scroller
    // that overflows then is the one that bounds it (one that grew along with it bounds nothing),
    // and what it holds beyond the seat is everything else on it. The boxes between the two are
    // read as well, because one that shrinks to its own place overflows before the surface does.
    // With no such scroller the stylesheet's ceiling stands, the window's.
    //
    // Never fitted inside a ResizeObserver's callback, which only asks for the next frame: a fit
    // resizes boxes no deeper than the ones watched, and the browser answers that with its loop
    // error. The next frame's fit runs before its layout, and one that finds the same room moves
    // nothing, so it ends there.
    var TIMELINE_PROBE = 100000;
    var TIMELINE_FLOOR_ROWS = 5; // under the scale's, the rows a timeline always shows
    var timelines = new Map();
    var timelinesQueued = new Set();
    var timelineFrame = false;

    function timelineSurface(seat, path) {
        for (var box = seat.parentElement; box && box !== document.body; box = box.parentElement) {
            path.push(box);
            if (box.scrollHeight > box.clientHeight && /auto|scroll/.test(getComputedStyle(box).overflowY))
                return box;
        }
        return null;
    }

    function timelineRoom(timeline, path) {
        var seat = timeline.seat;
        var room = null;
        seat.style.paddingBottom = TIMELINE_PROBE + "px";
        var surface = timelineSurface(seat, path);
        if (surface) {
            // Without the scrollbar only the probe brings, which would re-wrap what is beside it.
            var overflow = surface.style.getPropertyValue("overflow-y");
            var priority = surface.style.getPropertyPriority("overflow-y");
            surface.style.setProperty("overflow-y", "hidden", "important");
            var height = boxHeight(timeline.box);
            room = Math.min.apply(null, path
                .filter(function (box) { return box.scrollHeight > box.clientHeight; })
                .map(function (box) { return box.clientHeight - (box.scrollHeight - TIMELINE_PROBE - height); }));
            surface.style.removeProperty("overflow-y");
            if (overflow)
                surface.style.setProperty("overflow-y", overflow, priority);
        }
        seat.style.removeProperty("padding-bottom");
        return room;
    }

    function fitTimeline(timeline) {
        var box = timeline.box;
        if (!box.clientWidth)
            return;
        var path = [];
        var room = timelineRoom(timeline, path);
        if (room === null) {
            box.style.removeProperty("max-height");
            watchTimeline(timeline, []);
            return;
        }
        var grid = getComputedStyle(box.firstElementChild);
        var floor = grid.gridTemplateRows.split(" ")
            .slice(0, Number(grid.getPropertyValue("--ns-timeline-scales")) + TIMELINE_FLOOR_ROWS)
            .reduce(function (sum, row) { return sum + parseFloat(row); }, box.offsetHeight - box.clientHeight);
        // A pixel short: the heights read are whole numbers of boxes that need not be.
        box.style.maxHeight = Math.max(floor, Math.min(Math.floor(room) - 1, window.innerHeight)) + "px";
        watchTimeline(timeline, path);
    }

    // The room moves with the size of every box from the timeline up to its surface and of the
    // boxes beside them, and with one added or removed there. A box that draws none of its own
    // (display: contents, as a tab's panel) answers through its children.
    function watchTimeline(timeline, path) {
        var boxes = new Set([timeline.seat, timeline.box.firstElementChild]);
        timeline.added.disconnect();

        function watchChildren(parent) {
            timeline.added.observe(parent, { childList: true });
            Array.prototype.forEach.call(parent.children, function (child) {
                boxes.add(child);
                if (path.indexOf(child) < 0 && getComputedStyle(child).display === "contents")
                    watchChildren(child);
            });
        }

        path.forEach(function (box) {
            boxes.add(box);
            watchChildren(box);
        });
        timeline.watched.forEach(function (box) {
            if (!boxes.has(box))
                timeline.sized.unobserve(box);
        });
        boxes.forEach(function (box) {
            if (!timeline.watched.has(box))
                timeline.sized.observe(box);
        });
        timeline.watched = boxes;
    }

    function queueTimeline(timeline) {
        timelinesQueued.add(timeline);
        if (timelineFrame)
            return;
        timelineFrame = true;
        requestAnimationFrame(function () {
            timelineFrame = false;
            var queued = Array.from(timelinesQueued);
            timelinesQueued.clear();
            dropTimelines();
            queued.forEach(function (timeline) {
                if (timelines.has(timeline.box)) {
                    fitTimeline(timeline);
                    readTimeline(timeline);
                }
            });
        });
    }

    function dropTimelines() {
        timelines.forEach(function (timeline, box) {
            if (box.isConnected)
                return;
            timeline.sized.disconnect();
            timeline.added.disconnect();
            timeline.scaled.disconnect();
            timeline.folded.disconnect();
            timelines.delete(box);
        });
    }

    // Today's line centred in the width the names leave open, else the first day. Right-to-left
    // counts the days from the right and scrollLeft down from zero.
    function arriveTimeline(timeline) {
        var box = timeline.box;
        if (!timeline.arriving || !box.clientWidth)
            return;
        timeline.arriving = false;
        var now = box.querySelector(".ns-timeline-now");
        if (!now) {
            box.scrollLeft = 0;
            return;
        }
        var rtl = getComputedStyle(box).direction === "rtl";
        var middle = now.offsetLeft + now.offsetWidth / 2;
        var names = box.querySelector(".ns-timeline-corner").offsetWidth;
        var left = Math.max(0, (rtl ? box.firstElementChild.offsetWidth - middle : middle) - (box.clientWidth + names) / 2);
        box.scrollLeft = rtl ? -left : left;
    }

    // What a change of scale keeps: the day at the middle of what the names leave open, and how
    // far down the rows are. Read whenever either may have moved and never at the change itself:
    // a narrower grid pulls the scroll back as soon as it is laid out.
    function timelineDays(box) {
        var grid = box.firstElementChild;
        var names = box.querySelector(".ns-timeline-corner").offsetWidth;
        return {
            open: box.clientWidth - names,
            day: (grid.offsetWidth - names) / Number(getComputedStyle(grid).getPropertyValue("--ns-timeline-days")),
        };
    }

    function readTimeline(timeline) {
        var box = timeline.box;
        if (timeline.arriving || timeline.rescaling || !box.clientWidth)
            return;
        var days = timelineDays(box);
        timeline.middle = Math.floor((Math.abs(box.scrollLeft) + days.open / 2) / days.day);
        timeline.top = box.scrollTop;
    }

    // Waits for a size, as the arrival does: the scale may change in a tab that is closed.
    function rescaleTimeline(timeline) {
        var box = timeline.box;
        if (!timeline.rescaling || !box.clientWidth)
            return;
        timeline.rescaling = false;
        if (timeline.arriving || timeline.middle === undefined)
            return;
        var days = timelineDays(box);
        var left = Math.max(0, (timeline.middle + 0.5) * days.day - days.open / 2);
        box.scrollLeft = getComputedStyle(box).direction === "rtl" ? -left : left;
        box.scrollTop = timeline.top;
        readTimeline(timeline);
    }

    // The group whose fold a person asked for stays in view: its name may have been pinned with
    // its rows scrolled, and with them gone its own row is above what is seen. Answered as the
    // caller's change is drawn, before it is painted; the days are not touched.
    function settleFold(timeline, changes) {
        var name = timeline.folding;
        if (!name || !changes.some(function (change) { return change.target === name; }))
            return;
        timeline.folding = null;
        var box = timeline.box;
        var top = name.closest(".ns-timeline-group").offsetTop - box.querySelector(".ns-timeline-corner").offsetHeight;
        if (box.scrollTop > top)
            box.scrollTop = top;
        readTimeline(timeline);
    }

    // Opens a timeline (NsTimeline's box) as on arrival: now, or when it is first shown.
    function openTimeline(box) {
        if (!box)
            return;
        dropTimelines();
        var timeline = timelines.get(box);
        if (!timeline) {
            timeline = { box: box, seat: box.parentElement, arriving: false, watched: new Set() };
            timeline.sized = new ResizeObserver(function () {
                arriveTimeline(timeline);
                rescaleTimeline(timeline);
                readTimeline(timeline);
                queueTimeline(timeline);
            });
            timeline.added = new MutationObserver(function () { queueTimeline(timeline); });
            // The box's class is its scale. Answered before the new one is painted.
            timeline.scaled = new MutationObserver(function () {
                if (box.className === timeline.scale)
                    return;
                timeline.scale = box.className;
                timeline.rescaling = true;
                rescaleTimeline(timeline);
            });
            timeline.scale = box.className;
            timeline.scaled.observe(box, { attributeFilter: ["class"] });
            timeline.folded = new MutationObserver(function (changes) { settleFold(timeline, changes); });
            timeline.folded.observe(box, { subtree: true, attributeFilter: ["aria-expanded"] });
            box.addEventListener("scroll", function () { readTimeline(timeline); }, { passive: true });
            timelines.set(box, timeline);
            watchTimeline(timeline, []);
        }
        timeline.arriving = true;
        fitTimeline(timeline);
        arriveTimeline(timeline);
    }

    window.addEventListener("resize", function () { timelines.forEach(queueTimeline); });

    // A timeline is dragged by the mouse from its rows and from what does not move on them. A
    // finger scrolls it natively, a movable bar has the browser's own drag, and the names stay
    // text to select, or the button that folds their group. Under the threshold the press is still
    // a click.
    var TIMELINE_PAN_FROM = ".ns-timeline-track, .ns-timeline-group, .ns-timeline-bar, .ns-timeline-mark";
    var TIMELINE_PAN_NEVER = ".ns-timeline-movable, .ns-timeline-group > span";
    var TIMELINE_PAN_THRESHOLD = 4;
    var timelinePan = null;
    var timelinePanned = false;

    function endTimelinePan() {
        if (!timelinePan)
            return;
        // The click of this release, if it brings one, comes before any timer.
        if (timelinePan.moving) {
            delete timelinePan.box.dataset.nsPanning;
            timelinePanned = true;
            setTimeout(function () { timelinePanned = false; });
        }
        timelinePan = null;
    }

    document.addEventListener("pointerdown", function (e) {
        endTimelinePan();
        timelinePanned = false;
        if (e.pointerType !== "mouse" || e.button !== 0 || !(e.target instanceof Element)
            || !e.target.closest(TIMELINE_PAN_FROM) || e.target.closest(TIMELINE_PAN_NEVER))
            return;
        var box = e.target.closest(".ns-timeline");
        timelinePan = { box: box, id: e.pointerId, x: e.clientX, y: e.clientY, left: box.scrollLeft, top: box.scrollTop, moving: false };
    }, true);

    document.addEventListener("pointermove", function (e) {
        var pan = timelinePan;
        if (!pan || e.pointerId !== pan.id)
            return;
        // Released where the page could not hear it.
        if (!(e.buttons & 1) || !pan.box.isConnected) {
            endTimelinePan();
            return;
        }
        var x = e.clientX - pan.x, y = e.clientY - pan.y;
        if (!pan.moving) {
            if (Math.hypot(x, y) < TIMELINE_PAN_THRESHOLD)
                return;
            pan.moving = true;
            pan.box.dataset.nsPanning = "";
            pan.box.setPointerCapture(pan.id);
        }
        pan.box.scrollLeft = pan.left - x;
        pan.box.scrollTop = pan.top - y;
    }, true);

    ["pointerup", "pointercancel", "lostpointercapture"].forEach(function (name) {
        document.addEventListener(name, function (e) {
            if (timelinePan && e.pointerId === timelinePan.id)
                endTimelinePan();
        }, true);
    });

    // The press that may drag selects nothing on its way over the names.
    document.addEventListener("selectstart", function (e) {
        if (timelinePan)
            e.preventDefault();
    });

    document.addEventListener("click", function (e) {
        if (!timelinePanned)
            return;
        timelinePanned = false;
        e.preventDefault();
        e.stopPropagation();
    }, true);

    // The press that asks for a fold keeps the focus on the name: a folded bar goes when its group
    // opens, and not every browser focuses a button it clicks.
    document.addEventListener("click", function (e) {
        var pressed = e.target instanceof Element && !e.defaultPrevented
            && e.target.closest(".ns-timeline-group > span > button, .ns-timeline-group + .ns-timeline-bar");
        var timeline = pressed && timelines.get(pressed.closest(".ns-timeline"));
        if (!timeline)
            return;
        var name = pressed.closest(".ns-timeline-group") ? pressed : pressed.previousElementSibling.querySelector("button");
        timeline.folding = name;
        name.focus({ preventScroll: true });
    }, true);

    // Firefox starts no drag that carries no data, and Blazor's dragstart sets none: a
    // timeline's movable bar is handed an empty payload so its drag begins everywhere.
    document.addEventListener("dragstart", e => {
        if (e.target instanceof Element && e.target.closest(".ns-timeline-movable") && e.dataTransfer) {
            e.dataTransfer.setData("text/plain", "");
            e.dataTransfer.effectAllowed = "move";
        }
    });

    // Draws an inlined SVG mark to its artwork instead of its viewBox: a logo's file often
    // carries an unpainted margin (a square viewBox around a wide drawing) that the box then
    // draws as space. The ink is measured, not estimated: the union of the rendered
    // children's client rects, which carry strokes, caps and joins that getBBox() leaves
    // out, taken back into the root's units. An SVG with no viewBox gets one here; one that
    // cannot be measured keeps what it has.
    function fitMark(target) {
        var host = typeof target === "string" ? document.querySelector(target) : target;
        var svg = host instanceof SVGSVGElement ? host : host && host.querySelector(":scope > svg");
        if (!svg)
            return;
        var box;
        try {
            box = svg.getBBox();
        } catch (e) {
            return;
        }
        if (!(box.width > 0 && box.height > 0))
            return;
        var rootScreen = svg.getScreenCTM();
        var left = Infinity, top = Infinity, right = -Infinity, bottom = -Infinity;
        if (rootScreen) {
            var toRoot = rootScreen.inverse();
            svg.querySelectorAll("*").forEach(function (el) {
                if (!(el instanceof SVGGraphicsElement) || el.closest("defs, clipPath, mask, marker, pattern, symbol"))
                    return;
                var r = el.getBoundingClientRect();
                if (!(r.width > 0 || r.height > 0))
                    return;
                [[r.left, r.top], [r.right, r.top], [r.left, r.bottom], [r.right, r.bottom]].forEach(function (c) {
                    var p = new DOMPoint(c[0], c[1]).matrixTransform(toRoot);
                    left = Math.min(left, p.x);
                    top = Math.min(top, p.y);
                    right = Math.max(right, p.x);
                    bottom = Math.max(bottom, p.y);
                });
            });
        }
        if (!(right > left && bottom > top)) {
            left = box.x;
            top = box.y;
            right = box.x + box.width;
            bottom = box.y + box.height;
        }
        svg.setAttribute("viewBox", [left, top, right - left, bottom - top].join(" "));
    }

    // Where an anchor lands: the element carrying that id, brought into whatever box actually
    // scrolls around it. The browser's own fragment handling cannot do this one -- the address
    // carries the anchor before the document it names has been fetched, so the element the
    // browser looked for did not exist yet and the scroll it never made is not repeated.
    function scrollToId(id) {
        var el = document.getElementById(id);
        if (!el)
            return;
        el.scrollIntoView({ block: "start", behavior: "smooth" });
    }

    // A link whose destination only redraws a surface over the page the user is already on
    // drives itself: preventing its click's default is what stands Blazor's own link
    // interception down (it skips a click already defaultPrevented), so the move replaces the
    // history entry instead of pushing one. That prevention cannot be written in the markup --
    // `@onclick:preventDefault` is decided when the element renders, and whether a click
    // deserves to be prevented is a property of the click, not of the element. So the decision
    // is made here, on the same terms Blazor's own interceptor uses: a modifier or a
    // non-primary button means the user asked the BROWSER for this address -- open in a new
    // tab, a new window -- and the anchor still carries the whole address, surface query
    // included. The C# side reads the same flags and stands down for the same clicks
    // (NsLink.Follow), so the tab opens and nothing moves in place behind it.
    //
    // Capture on the document is deliberate: it is the first listener on the event's path, so
    // this answers before Blazor's own delegated listener no matter which registered first.
    function onDocumentClick(e) {
        if (e.defaultPrevented || e.button !== 0 || e.ctrlKey || e.shiftKey || e.altKey || e.metaKey)
            return;

        const target = e.target;

        if (!target || typeof target.closest !== "function")
            return;

        if (target.closest(".ns-link-intercept"))
            e.preventDefault();
    }

    document.addEventListener("click", onDocumentClick, true);

    // THE SKIP LINK lands the CURSOR on the content and not merely the scroll.
    // A fragment link does that by itself in a plain document -- the browser focuses the target
    // when it can hold focus, which is what NsMainLayout's tabindex is for -- but not in this
    // one: Blazor intercepts a same-page address and routes it itself, and its own handling
    // scrolls without moving focus. So the gesture is completed here, where the element is,
    // rather than through an interop call the layout would have to make for a link that already
    // names its target.
    //
    // Bubble phase and after the fact: nothing about the navigation is being prevented, and a
    // click the capture listener above stood down from is still this one's.
    function onSkipClick(e) {
        const target = e.target;

        if (!target || typeof target.closest !== "function")
            return;

        const skip = target.closest(".ns-skip");

        if (!skip)
            return;

        const content = document.getElementById((skip.getAttribute("href") || "").replace(/^#/, ""));

        if (content)
            content.focus();
    }

    document.addEventListener("click", onSkipClick);

    // THE ENTER POLICY, and the only code in the house that decides whether an Enter keystroke
    // may submit a form: Enter commits what is being typed and does what the control in front
    // of the person means, and a DOCUMENT is submitted by its own button or by Ctrl+Enter (the
    // keyboard layer below) -- never by a stray Enter in the middle of it. No page and no kit
    // carries a second answer, which is why nothing of this is written in markup:
    // `@onkeydown:preventDefault` is decided when the element renders, and every read below is a
    // property of the KEYSTROKE -- which list was open, which form the cursor was standing in --
    // read off the DOM at the instant it is pressed. Capture for onDocumentClick's reason as
    // well: first on the event's path, so no handler between the control and the document can
    // cost this its answer by stopping propagation.
    //
    // Three Enters are the browser's own and are left alone: a text area's is a new line, a
    // focused button's is its press -- the policy reaches for a box being typed into and for
    // nothing else, so the controls standing in the same form are pressed by the platform the
    // way they always were -- and a form that IS the question -- a sign-in, a filter bar, a box
    // standing alone -- keeps the implicit submission, which is what the last read below
    // measures by asking the form how many fields it renders.
    // A box owns an open list when it is a combobox the vendor marks expanded, when a lookup's
    // arrows have reached one of its entries (data-ns-entries, NsAutocomplete), or when it
    // stands inside an NsDropdown that is open (the host's plain field cannot be handed the
    // attribute). Scoped to the box itself for the combobox, so a button carrying aria-expanded
    // keeps its own Enter.
    function ownsOpenList(target) {
        if (target.getAttribute("role") === "combobox" && target.getAttribute("aria-expanded") === "true")
            return true;

        if (target.getAttribute("data-ns-entries") === "reached")
            return true;

        return target.getAttribute("data-ns-field") === "true"
            && target.closest("[data-ns-dropdown-open='true']") !== null;
    }

    // The arrows are an open list's as soon as it draws an entry to reach, options or none: the
    // vendor writes aria-expanded only while there are options, and a list of entries alone is
    // still walked. Enter over such a list keeps ownsOpenList's narrower read -- nothing reached,
    // nothing of the list's to press.
    function ownsArrows(target) {
        return ownsOpenList(target) || target.getAttribute("data-ns-entries") === "open";
    }

    function onDocumentKeyDown(e) {
        if (e.defaultPrevented || e.key !== "Enter")
            return;

        // A modified Enter is not this policy's: Ctrl+Enter is the document's own submit and is
        // answered by the control declaring it (the keyboard layer below).
        if (e.ctrlKey || e.metaKey || e.altKey || e.shiftKey)
            return;

        const target = e.target;

        if (!target || typeof target.getAttribute !== "function" || typeof target.closest !== "function")
            return;

        // Enter over an open list belongs to the list: it picks what is highlighted, and the
        // form the box stands in is not part of that gesture. The browser disagrees -- a text
        // input inside a form implicitly submits it on Enter -- and the two answers ride the
        // SAME keystroke: the submission is the keydown's default action, and the pick is made
        // from the keyup (MudAutocomplete.OnInputKeyUpAsync; its keydown answers Tab and the
        // arrows and nothing else). So the form was saved on the keystroke that was only
        // choosing an article. Preventing a keydown's default does not suppress the keyup after
        // it, so the pick is left exactly as it was and only the submission is taken away.
        //
        // `aria-expanded` is the platform's own word for "a list is open", read at the moment it
        // is asked rather than a mark the house would have to stamp on every combobox it wraps.
        // On a lookup the vendor writes it only while the list is open AND has options, which is
        // exactly the keystroke that picks. NsSelect and NsMultiSelect stamp the same two words
        // on their own input, so this names no component and needs no second condition.
        //
        // Scoped to the combobox ITSELF, never to whatever is expanded around it: an expander's
        // chevron and a menu's face are buttons that carry the same attribute, and a button's
        // Enter IS its activation -- preventing that would cost them the keyboard.
        if (ownsOpenList(target)) {
            e.preventDefault();
            return;
        }

        // Everything below is about a box being TYPED INTO, which is what the field mark says
        // (NsFieldBase writes it on every field's input). An Enter that landed anywhere else
        // keeps whatever the platform gives it -- and on a focused BUTTON that is the button's
        // own activation, which is the keydown's default action: a row's pencil, its Confirmar,
        // a menu's face and the submit itself all stand inside the very form and the very grid
        // rows the two reads below answer for, so without this they would be pressed by nobody.
        if (target.getAttribute("data-ns-field") !== "true")
            return;

        // A text area's Enter is the line it writes, and Ctrl+Enter above is what submits the
        // document from inside one -- except in a COMPOSER (NsComposer), where the words
        // being typed ARE the message and nothing else is being written: there Enter sends and
        // Shift+Enter writes the line, which is what every chat on earth has taught the hand.
        // The modified keystroke never reaches here, so the Shift half is the policy standing
        // down and leaving the browser its own newline.
        if (target.tagName === "TEXTAREA") {
            const composer = target.closest(".ns-send");

            // A candidate being composed (an accent held, a CJK pick) ends on an Enter that
            // belongs to the word: the person is still writing, and the message is not sent
            // under them. Read per keystroke, because composing is a state of the keystroke.
            if (!composer || e.isComposing)
                return;

            // The plain Enter is never a LINE in a composer -- Shift+Enter is, and it never
            // reaches here -- so the key either sends or does nothing at all, and an empty box
            // does not answer it with a blank line nobody asked for.
            e.preventDefault();

            // What it presses is the composer's own send, so a blank box and a send already in
            // flight refuse the key for the single reason they grey that face out
            // (NsComposer's blank rule, NsSubmit's FormRunning) -- no second rule here to
            // come apart from it.
            const send = composer.querySelector('button[type="submit"]');

            if (send && live(send))
                activate(send);

            return;
        }

        // THE MAP's Enter: the box in the drawer filters the app's own entries (NsNavMenu), and
        // Enter opens the first one still shown -- the palette standard, and literally that
        // entry's own link, so the key goes where the click would. The entries are read at the
        // instant it is pressed, so what "the first one" means is whatever the filter left; an
        // entry no hand could reach is not one, which is also what makes this nothing on a
        // phone with the drawer closed. Prevented either way: the box stands in no form, and a
        // filtered map with no match is not a page to reload.
        if (target.closest(".ns-nav-find")) {
            e.preventDefault();

            // The LINK inside the marked entry: the vendor hangs a class handed to its nav link
            // on the row's wrapper and not on the anchor, and a wrapper is not a thing a click
            // navigates.
            //
            // A row carrying the mark is a row this key presses, whoever drew it: the map's own
            // entries -- a command entry's button as readily as a link -- and under them whatever
            // a module found for the term (NsNavMenu's INavMenuSearch), which is how one policy
            // means the menu where the menu answered and the first record where it did not.
            //
            // Where nothing marked stands at all the one row drawn is the app's own way on with
            // what was typed (NsNavMenu's NoMatch), and it is pressed by the same key: its
            // control is a BUTTON as often as a link -- taking a question somewhere is not
            // navigating -- so both shapes are named. Never both lists at once: the row exists
            // only while zero marked rows do, so document order is still "the first one shown".
            const entry = Array.from(document.querySelectorAll(
                ".ns-nav-entry a[href], .ns-nav-command button, .ns-nav-nomatch button, .ns-nav-nomatch a[href]")).find(live);

            if (entry)
                entry.click();

            return;
        }

        // A GRID's own Enter: the row is confirmed and the cursor keeps going down the column
        // being typed in -- the next row opened for it where the host opens one row at a time,
        // and a new row where there is none below, which is a counter writing a sale line after
        // line without reaching for the mouse. A row that ends at its own confirm (ns-row-ends)
        // is confirmed and nothing else. Never the document: a grid is a FIELD of the document it
        // stands in, and confirming a line is not saving a sale.
        const grid = target.closest(".ns-cells");
        const row = grid ? target.closest(CELL_ROW) : null;

        if (row) {
            e.preventDefault();

            // A box that searches answers the row's Enter itself (data-ns-row-enter, a posture
            // written from its first render): it confirms the row once its answer is taken, or at
            // once where the key resolved nothing (confirmRow). Read off its STATE instead, the
            // key can land before the render that says a code is waiting -- a reader's burst does
            // -- and the row would be confirmed, and refused, on a product nobody had resolved.
            if (target.getAttribute("data-ns-row-enter") === "true")
                return;

            advanceCells(grid, target, row, 1, true);
            return;
        }

        // The box that ANSWERS Enter itself: a mailbox taken into a chip list, a scanned code
        // resolved into a line (NsTextFieldBase.TakesEnter, which stamps this). The keystroke
        // already means "the entry is finished", and the form saving the whole document on the
        // same one is the second meaning nobody asked for -- a counter passing ten boxes over a
        // reader would close the sale on the first.
        if (target.getAttribute("data-ns-commits") === "true") {
            e.preventDefault();
            return;
        }

        // And a field of a DOCUMENT: Enter ends the entry and does nothing else -- no submit and
        // no focus move, because Tab is what moves and Enter keeps one meaning per control. What
        // tells a document from a question is the form's own word for it (NsForm, which stamps
        // data-ns-tracked) together with how many fields it actually renders at this instant: a
        // tracked form of ONE field is a question too -- a dialog collecting an amount, a page's
        // single box -- and keeps the submission, which is where the industry's own split falls.
        const form = target.closest('form[data-ns-tracked="true"]');

        if (form && form.querySelectorAll('[data-ns-field="true"]').length > 1)
            e.preventDefault();
    }

    document.addEventListener("keydown", onDocumentKeyDown, true);

    // A SELECT's type-ahead is the house's (NsSelect.OnTyped): the vendor's key interceptor,
    // delegated on the select, would jump on the letter alone and choose what it lands on, and its
    // Home and End choose too. So a printable key, Home or End typed in the box never reaches it,
    // and is handed instead to the span NsSelect wraps around the select -- outside the
    // interceptor, inside Blazor's own delegation. Space stays the vendor's: it opens the list.
    //
    // The pause that starts a new prefix is measured here, from the moment the field finished
    // answering the last letter to the next key's own timestamp: the first letter typed in a closed
    // box renders the whole list before the dispatch returns, and a key typed meanwhile waits for
    // it, so a clock read when the field answers splits one word in two. The span hears a key that
    // joins the prefix as a repeat. The interval is the WAI-ARIA select-only example's.
    const SELECT_TYPING_PAUSE = 500;

    function onSelectTyped(e) {
        if (e.isComposing || e.ctrlKey || e.metaKey || e.altKey || typeof e.key !== "string")
            return;

        if (e.key !== "Home" && e.key !== "End" && (e.key.length !== 1 || e.key.trim() === ""))
            return;

        const target = e.target;

        if (!target || typeof target.closest !== "function" || target.getAttribute("role") !== "combobox")
            return;

        const keys = target.closest(".ns-select-keys");

        if (!keys)
            return;

        const letter = e.key.length === 1;
        const joins = letter && keys.nsTypedAt !== undefined && e.timeStamp - keys.nsTypedAt <= SELECT_TYPING_PAUSE;

        e.stopPropagation();
        keys.dispatchEvent(new KeyboardEvent("keydown", { key: e.key, repeat: joins, bubbles: true }));

        keys.nsTypedAt = letter ? performance.now() : undefined;

        // The key's own task runs on past the dispatch; its end is when the field has answered.
        if (letter) {
            const answered = keys.nsTypedAt;

            setTimeout(() => {
                if (keys.nsTypedAt === answered)
                    keys.nsTypedAt = performance.now();
            });
        }
    }

    document.addEventListener("keydown", onSelectTyped, true);

    // The grid's move, which is the one half of the policy that is not a prevention: the press is
    // literally the row's own control (.ns-row-commit, .ns-row-edit, .ns-cells-add, written by
    // NsTable and NsListEditor), so the key runs the code the button runs and the host keeps
    // deciding what a commit means and what a refused row does. What the key adds is the MOVE,
    // which is a DOM gesture and belongs on this side for focusFirst's reason.
    //
    // A frame before the first press: this listener answers in the capture phase, before the
    // keystroke has reached the box at all, and a click dispatched from here would be processed
    // ahead of the box's own commit -- the row confirmed from a value the keystroke had not
    // finished writing.
    // `step` is which way the cursor goes and `adding` whether running out of rows means making
    // one: Enter walks DOWN and writes the next line where there is none, and the arrows walk
    // either way and stop at the ends -- a grid is not a ring.
    //
    // A row marked ns-row-ends (NsTable's OnRowConfirmed) gives Enter no move: the press tells
    // the screen, which places the cursor itself, so the arrows leave such a row by a control
    // that commits and tells nobody.
    async function advanceCells(grid, from, row, step, adding) {
        const cell = from.closest("td");
        const column = cell ? cell.cellIndex : -1;
        const at = rowsOf(grid).indexOf(row);

        if (at < 0)
            return;

        const ends = adding && row.classList.contains("ns-row-ends");

        await frame();

        const open = rowAt(grid, at);
        const commit = (adding ? null : open?.querySelector(".ns-row-leave")) ?? open?.querySelector(".ns-row-commit");

        // Leaving an open row is CLOSING it, and the only thing that may close it is the row's
        // own Confirmar: a host that opens one row at a time greys every other row's pencil
        // while one is open, so a move that skipped this would have nothing to move onto -- and
        // a second mechanism for closing a row is exactly what this does not have.
        if (commit) {
            commit.click();

            // A row the host REFUSED stays open with its reason on it, and the cursor stays in
            // it: the move is what the confirm earned, not what the keystroke asked for.
            const closed = await until(() => !rowAt(grid, at)?.querySelector(".ns-row-commit"));

            if (!closed)
                return;
        } else if (ends) {
            open?.querySelector(".ns-row-end")?.click();
        }

        if (ends) {
            rest(grid, at);
            return;
        }

        if (rowAt(grid, at + step)) {
            await placeInRow(grid, at + step, column);
            rest(grid, at);
            return;
        }

        const add = adding ? addControl(grid) : null;

        if (add && live(add)) {
            add.click();

            const field = await until(() => cellField(grid, rowsOf(grid).length - 1, -1));

            // The host places the cursor in the row it opened too (placeOpenRow), and whichever
            // of the two gets there second finds it already there: the box takes one focus.
            if (field) {
                if (document.activeElement !== field)
                    place(field);
                return;
            }
        }

        rest(grid, at);
    }

    // Enter that a field answered ITSELF (data-ns-row-enter): the autocomplete took the one
    // article the code names, or found nothing to resolve, and the policy above left the
    // keystroke to it. The cursor is still in the box, so the row it stands in is answered
    // exactly as Enter in a cell answers it. Outside a grid it is nothing.
    function confirmRow() {
        const from = document.activeElement;

        if (!from || typeof from.closest !== "function")
            return;

        const grid = from.closest(".ns-cells");
        const row = grid ? from.closest(CELL_ROW) : null;

        if (row)
            advanceCells(grid, from, row, 1, true);
    }

    // The row a host just opened, asked for by the host after the render that drew it: the
    // pointer's Agregar and a page's own Add() open a row the person is about to type into, so
    // the cursor goes to its first box whatever held it before -- the same box Enter's add
    // reaches. The open row is the one carrying its own Confirmar, which a host draws on one row
    // at a time.
    async function placeOpenRow(selector) {
        const field = await until(() => {
            const grid = document.querySelector(selector);
            const row = grid ? rowsOf(grid).find(r => r.querySelector(".ns-row-commit")) : null;

            return row ? typable(row) : null;
        });

        if (field && document.activeElement !== field)
            place(field);
    }

    // Where the cursor comes to rest when the move was not made -- the arrows ran out of grid,
    // the row ends at its own confirm and the screen placed no cursor, or the last row was confirmed and there is no way in to press: the row the keystroke
    // confirmed, on its own pencil, which is both what names that row and the way back into it.
    // Confirming a row takes its boxes off the screen with the cursor inside them, and a
    // keystroke never drops the focus on the document body (WCAG 2.4.3) -- it is the answer a
    // refused row already gets, which is the row itself. Asked only where the cursor WAS
    // dropped, so a row that kept it, a refused row and the row a move did reach are untouched.
    function rest(grid, index) {
        const active = document.activeElement;

        if (active && active !== document.body)
            return;

        const pencil = rowAt(grid, index)?.querySelector(".ns-row-edit");

        if (pencil && live(pencil))
            pencil.focus();
    }

    // THE GRID's own arrows and its Delete, beside the Enter policy above and for its reason:
    // which row the cursor is on is a property of the KEYSTROKE, read off the DOM at the instant
    // it is pressed, and the press is literally that row's own control.
    //
    // Up and Down are the MOVE Enter makes, either way and stopping at the ends: a grid is not a
    // ring, so the row above the first and the row below the last are nowhere, and only Enter
    // writes a line that is not there yet. Left and Right are not here at all -- inside a cell
    // being typed in they are the caret's, which is what the ARIA grid pattern hands the control
    // in edit mode, and Tab is what crosses cells.
    //
    // Delete presses the row's own Delete, with whatever confirmation that button already
    // carries, and only while the cursor is NOT in a box: there the key is the character the
    // hand meant, the same WCAG 2.1.4 ground "/" stands on.
    function onCellsKeyDown(e) {
        if (e.defaultPrevented || e.isComposing || e.ctrlKey || e.metaKey || e.altKey || e.shiftKey)
            return;

        if (e.key !== "ArrowUp" && e.key !== "ArrowDown" && e.key !== "Delete")
            return;

        const target = e.target;

        if (!target || typeof target.closest !== "function" || typeof target.getAttribute !== "function")
            return;

        const grid = target.closest(".ns-cells");
        const row = grid ? target.closest(CELL_ROW) : null;

        if (!row)
            return;

        const field = target.getAttribute("data-ns-field") === "true";

        if (e.key === "Delete") {
            if (field || typing())
                return;

            const remove = row.querySelector(".ns-row-delete");

            if (!remove || !live(remove))
                return;

            e.preventDefault();
            remove.click();
            return;
        }

        // The arrows move the cursor between BOXES, so they are the move only where there is a
        // cursor to move: a focused button inside the row keeps the platform's own arrow, and a
        // text area's arrows are its lines. An open list owns them outright -- they walk its
        // options and its entries (ownsArrows).
        if (!field || target.tagName === "TEXTAREA")
            return;

        if (ownsArrows(target))
            return;

        // The keystroke is taken OUTRIGHT, propagation and all, which the two listeners above
        // never need to do: a number box steps its own value on these two keys and it does that
        // from its own handler rather than as the keydown's default action, so preventing the
        // default alone left the row it was leaving incremented by one. Capture plus this is
        // what keeps the key from reaching the box at all. A numeric box's spinner arrows are
        // still there for a pointer; inside a grid the keys are the grid's.
        e.preventDefault();
        e.stopPropagation();
        e.stopImmediatePropagation();

        advanceCells(grid, target, row, e.key === "ArrowDown" ? 1 : -1, false);
    }

    document.addEventListener("keydown", onCellsKeyDown, true);

    // THE SEGMENTED CONTROL's keys (NsSegmentedControl): the arrows move the cursor between the
    // options and pick none, going round at the ends, and Enter and Space are the native button's
    // press. Left and Right follow the eye, so they swap where the page reads right to left.
    //
    // The markup's one Tab stop is the picked option. While the cursor stands on another, Tab
    // would find the picked one on its way out, so the stop is lent to the option it leaves from
    // and goes back once the cursor is out.
    function onSegmentKeyDown(e) {
        if (e.defaultPrevented || e.ctrlKey || e.metaKey || e.altKey || !(e.target instanceof Element))
            return;

        const segment = e.target.closest(".ns-segment");

        if (!segment)
            return;

        const segments = [...segment.parentElement.querySelectorAll(":scope > .ns-segment")];

        if (e.key === "Tab") {
            tabStopOn(segments, segment);
            return;
        }

        if (e.shiftKey || !["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"].includes(e.key))
            return;

        const rtl = getComputedStyle(segment).direction === "rtl";
        const forward = e.key === "ArrowDown" || e.key === (rtl ? "ArrowLeft" : "ArrowRight");
        const next = (segments.indexOf(segment) + (forward ? 1 : -1) + segments.length) % segments.length;

        e.preventDefault();
        segments[next].focus();
    }

    function onSegmentLeft(e) {
        const group = e.target instanceof Element ? e.target.closest(".ns-segmented") : null;

        if (!group || group.contains(e.relatedTarget))
            return;

        const segments = [...group.querySelectorAll(":scope > .ns-segment")];

        tabStopOn(segments, segments.find(segment => segment.getAttribute("aria-checked") === "true") || segments[0]);
    }

    function tabStopOn(segments, stop) {
        for (const segment of segments)
            segment.setAttribute("tabindex", segment === stop ? "0" : "-1");
    }

    document.addEventListener("keydown", onSegmentKeyDown, true);
    document.addEventListener("focusout", onSegmentLeft, true);

    // The cursor's own step onto another row, down the column being typed in. Where the host
    // opens one row at a time that step IS opening the row for editing -- the pencil's own code
    // again, so the host keeps deciding what opening a row means. A grid whose every row is
    // already a row of boxes has no pencil and nothing to open: the cursor just moves.
    async function placeInRow(grid, index, column) {
        const pencil = rowAt(grid, index)?.querySelector(".ns-row-edit");

        if (pencil && live(pencil)) {
            pencil.click();
            await until(() => cellField(grid, index, column));
        }

        const field = cellField(grid, index, column);

        if (field)
            place(field);
    }

    // The way in stands in the grid's own bar, above the rows and outside them -- the one seat
    // Agregar has (ui/hosts.md) -- so it is a SIBLING of the rows and the search is made from
    // their parent. Where the bar draws no control, because the page adds from chrome of its
    // own, the host keeps the same one undrawn beside the rows: the key presses a control of
    // the GRID's whatever the page around it draws, and never the page's own.
    function addControl(grid) {
        return grid.querySelector(".ns-cells-add")
            ?? grid.parentElement?.querySelector(".ns-cells-add")
            ?? null;
    }

    function frame() {
        return new Promise(resolve => requestAnimationFrame(resolve));
    }

    // What a press asked Blazor for is not in the DOM on the line after it -- the renderer
    // answers on its own circuit. Half a second of frames, after which the move is simply not
    // made: a keystroke never raises.
    async function until(find, frames) {
        for (let left = frames ?? 30; left > 0; left--) {
            const found = find();

            if (found)
                return found;

            await frame();
        }

        return null;
    }

    // A row of a grid, as either of the two hosts draws one (NsTable's body rows, NsListEditor's
    // items). A control inside the grid but outside every row -- a toolbar's own search box --
    // is not in this policy at all and keeps whatever Enter it had.
    const CELL_ROW = "tbody > tr, .ns-list-editor-item";

    // The rows in the order they are read. Read again on every step rather than held: each press
    // above is a render, and a row element the renderer replaced is an element nothing can be
    // focused inside.
    function rowsOf(grid) {
        return Array.from(grid.querySelectorAll(CELL_ROW));
    }

    function rowAt(grid, index) {
        return index >= 0 ? rowsOf(grid)[index] ?? null : null;
    }

    // The box the cursor goes to: the one in that column where the column has one, and the
    // row's first otherwise -- a list editor's row has no columns to count, and a column whose
    // cell holds a derived total or a locked value has nothing to type into.
    function cellField(grid, index, column) {
        const row = rowAt(grid, index);

        if (!row)
            return null;

        const cell = column >= 0 && row.cells ? row.cells[column] : null;

        return typable(cell) ?? typable(row);
    }

    // A row's tick (NsTable's selection cell, drawn first on every row, the open one included)
    // is an input nobody types into: a scan sent there lands nowhere.
    function typable(scope) {
        if (!scope)
            return null;

        for (const candidate of scope.querySelectorAll(TYPABLE)) {
            if (candidate.offsetParent !== null && !candidate.closest(".ns-select"))
                return candidate;
        }

        return null;
    }

    // THE KEYBOARD LAYER. A chord is declared by the control that runs it (NsKeys, which writes
    // data-ns-keys) and this layer does one thing with it: find the control on screen declaring
    // the chord just pressed and activate it. So the key runs exactly the code the click runs,
    // the key cap on the button and the dispatch are one declaration, and a chord nothing on this
    // screen declares does nothing at all -- a control that is hidden, disabled or simply not
    // rendered takes its key with it, with no list of active shortcuts to keep in step.
    //
    // Written here and not in the markup for onDocumentClick's reason plus one of its own: the
    // control that answers a chord is never the element the keystroke landed on, so there is no
    // element whose own @onkeydown would ever see it. Capture for the same reason as the two
    // listeners above -- first on the path, so no handler between the focus and the document can
    // cost a chord its answer.
    //
    // Escape is here for a PAGE alone, and only for the key nothing else answers (ESCAPED): a
    // routed overlay answers it itself (NsCloseOnEscape) and a hosted dialog through the
    // vendor's own CloseOnEscapeKey, both through the guard the X goes through, so the close
    // they draw declares the chord for the key cap and aria-keyshortcuts and is never pressed
    // from here -- that would close the surface twice.
    //
    // `character` is the WCAG 2.1.4 question and not the modifier one: a chord typed as a
    // character must not act while somebody is writing one, which is "/" and "?" -- while F2
    // and F3 write nothing, so they answer from inside a box too, which is the whole reason the
    // desktop spends them on edit and find.
    const CHORDS = [
        { chord: "Ctrl+Enter", key: "enter", modified: true, character: false },
        { chord: "Ctrl+S", key: "s", modified: true, character: false },
        { chord: "Ctrl+K", key: "k", modified: true, character: false },
        { chord: "/", key: "/", modified: false, character: true },
        { chord: "?", key: "?", modified: false, character: true },
        { chord: "F2", key: "f2", modified: false, character: false },
        { chord: "F3", key: "f3", modified: false, character: false },
        { chord: "Esc", key: "escape", modified: false, character: false }
    ];

    // ESCAPED: what answers Escape before a page does, the innermost open thing winning it
    // (ui/menus.md). Asked on the keydown, before any of them has closed: a lookup's list closes
    // on the key up, the others on the next turn. Open anywhere -- a popover (a lookup's list, a
    // menu, a dropdown, a help bubble), a hosted dialog, the camera -- because a list a pointer
    // opened keeps the cursor on its trigger, outside it. Covering the page -- a routed modal, a
    // drawer standing over it (the app's map below its breakpoint, an overlay aside) whose
    // backdrop is shown, and the companion region while it is fixed over the whole frame (below
    // its breakpoint, and above it while it fills the screen) -- because a click on the backdrop leaves the cursor on the body, the hamburger
    // keeps it on the bar, and a window narrowed past the breakpoint leaves it on the page: the
    // page under them is out of reach either way. Around the cursor -- a surface that owns the
    // key (NsCloseOnEscape writes the mark), an open expander and a lookup holding a value, whose
    // Escape clears it -- because those hear only a key pressed inside them, and a docked aside
    // leaves the page beside it in reach. The docked map is the frame's and not the page's, so a
    // key pressed in it is no page's either.
    const ESCAPE_OPEN = ".mud-popover-open, .mud-dialog, .ns-dialog, .ns-camera";
    const ESCAPE_COVER = ".mud-drawer-overlay--open";
    const ESCAPE_FIXED = ".ns-companion";
    const ESCAPE_AROUND = "[data-ns-escape], .ns-expander-open, .ns-lookup-keys[data-ns-held], .mud-dialog, .mud-popover, .ns-nav-drawer";

    function escaped(e) {
        if (document.querySelector(ESCAPE_OPEN))
            return true;

        // The vendor renders a drawer's backdrop at every width and shows it by media query, so
        // only a drawn one covers anything.
        if (Array.from(document.querySelectorAll(ESCAPE_COVER)).some(el => el.getClientRects().length > 0))
            return true;

        // The companion stands in flow beside the page and covers it only where ns-mud.css fixes
        // it over the frame: below its breakpoint, and wherever it fills the screen.
        if (Array.from(document.querySelectorAll(ESCAPE_FIXED)).some(el => getComputedStyle(el).position === "fixed"))
            return true;

        return e.target instanceof Element && e.target.closest(ESCAPE_AROUND) !== null;
    }

    // Which chord a keystroke is, or nothing. Cmd counts as Ctrl: the chord is written in
    // Ctrl's spelling alone, and a Mac's hand reaches for the key in its own place.
    // Shift and Alt are never part of a chord the house claims, so a keystroke carrying one is
    // somebody else's -- except where the key itself needs Shift to be typed at all ("?"),
    // which `key` already accounts for because it is the CHARACTER and not the physical key.
    function chordOf(e) {
        const modified = e.ctrlKey || e.metaKey;

        if (e.altKey || (modified && e.shiftKey))
            return null;

        const key = typeof e.key === "string" ? e.key.toLowerCase() : "";

        for (const candidate of CHORDS) {
            if (candidate.key === key && candidate.modified === modified)
                return candidate.chord;
        }

        return null;
    }

    // A Mac presses Ctrl's chords with Cmd (chordOf), so a key cap there reads ⌘: the cap writes
    // both spellings and the stylesheet keeps the one this class names (ns-mud.css, THE KEY CAP).
    const agent = navigator.userAgentData;
    const mac = agent && typeof agent.platform === "string"
        ? agent.platform === "macOS"
        : /^Mac/.test(navigator.platform || "");

    document.documentElement.classList.toggle("ns-mac", mac);

    // WCAG 2.1.4: a chord that IS a character must not act while the person is typing, or "/"
    // and "?" are characters they can never write. role=combobox covers the search box of a lookup, which is
    // a text field the browser does not type-check as one.
    function typing() {
        const el = document.activeElement;

        if (!el || typeof el.matches !== "function")
            return false;

        return el.matches('textarea, [contenteditable="true"], [role="combobox"], input:not([type="checkbox"]):not([type="radio"]):not([type="button"]):not([type="submit"]):not([type="file"])');
    }

    // A control is only a candidate while a hand could reach it: the chord does what the click
    // does, so what the click cannot do the key must not either. offsetParent for focusFirst's
    // reason -- a control on a tab NsTabs has not switched to is display:none and still in the
    // DOM -- and aria-disabled beside the attribute because the vendor's own buttons mark a
    // refusal both ways. Visibility because the page under a companion that fills the screen is
    // hidden and keeps its boxes (ns-mud.css): its Guardar must not answer Ctrl+S unseen.
    //
    // A CLOSED DRAWER is the one surface none of those three answer for: it is not taken out of
    // the document and not hidden, it is slid off the side of the screen, so the map's own
    // search box behind a closed nav drawer would otherwise take the cursor where nobody can
    // see it and a filtered menu nobody can read would navigate on Enter. The vendor's own word
    // for the state, named here for WHISPER_SELECTOR's reason -- the price of the two languages
    // is that this one is kept in step by hand.
    function live(el) {
        return el.offsetParent !== null
            && getComputedStyle(el).visibility !== "hidden"
            && !el.disabled
            && el.getAttribute("aria-disabled") !== "true"
            && el.closest(".mud-drawer--closed") === null;
    }

    function chordTarget(chord) {
        // A page's Escape is a control of the page's own, never one standing in a surface that
        // answers the key itself.
        const declared = Array.from(document.querySelectorAll("[data-ns-keys]"))
            .filter(el => (el.getAttribute("data-ns-keys") || "").split(" ").includes(chord) && live(el))
            .filter(el => chord !== "Esc" || el.closest(ESCAPE_AROUND) === null);

        const focused = document.activeElement;
        const closest = focused && typeof focused.closest === "function" ? selector => focused.closest(selector) : () => null;

        // The grid ROW the cursor is on owns the chord before the form around it: every row
        // declares the same F2 on its own pencil, so the one that answers has to be the row the
        // hand is on and not whichever happens to be last on the page. First inside the row
        // because a row nests no surface -- its own Editar is the one in front of the person.
        const row = closest(CELL_ROW);
        const inRow = row ? declared.filter(el => row.contains(el)) : [];

        if (inRow.length > 0)
            return inRow[0];

        // The form the cursor is standing in owns the chord, whatever else is on screen: a
        // person pressing Ctrl+Enter inside an aside's form means that form's submit and not
        // the one on the page behind it.
        const form = closest("form");
        const inForm = form ? declared.filter(el => form.contains(el)) : [];

        if (inForm.length > 0)
            return inForm[inForm.length - 1];

        // The app's MAP is not the page: the nav drawer carries a search box of its own, and
        // "/" belongs to the search of the screen the person is reading.
        const onPage = declared.filter(el => !el.closest(".ns-nav-drawer"));
        const pool = onPage.length > 0 ? onPage : declared;

        // Last in document order, which is the innermost surface open: an overlay is rendered
        // after the page it stands over -- the aside's drawer and the dialog provider are both
        // later siblings of the main content (NsMainLayout) -- so a chord the page also
        // declares is answered by what is on top of it.
        return pool.length > 0 ? pool[pool.length - 1] : null;
    }

    // A box is activated by being ready to type in, never by being clicked: "/" means land the
    // cursor in the search, and the box selects its own content on focus (NsFieldBase).
    function activate(el) {
        if (el.matches("input, textarea")) {
            el.focus();
            return;
        }

        // The pickers (a date, a time, a colour) commit on the leave, and a mouse press leaves
        // them first where a chord does not: the box blurs before the control acts, and the
        // cursor goes back to it, never to the document body.
        const focused = document.activeElement;
        const leaves = focused && focused !== el && focused.matches("input, textarea, select");

        if (leaves)
            focused.blur();

        try {
            press(el);
        } finally {
            if (leaves && focused.isConnected && (!document.activeElement || document.activeElement === document.body))
                place(focused);
        }
    }

    function press(el) {
        // A SUBMIT is pressed through its form, naming itself the submitter, which is what a
        // click on it means. Not by the click itself: a click dispatched from script runs the
        // button's own handler to completion inside the dispatch -- renderer batch included --
        // so a hero that greys itself out while the form runs (NsSubmit, FormRunning) is
        // already disabled when the click's activation behaviour would have submitted, and the
        // browser skips it. The chord then pressed a button that did nothing, silently.
        if (el.form && el.type === "submit") {
            el.form.requestSubmit(el);
            return;
        }

        el.click();
    }

    // The controls of an offer, each a row of the lookup's list to the arrows. A menu with a face
    // of its own is that face: the vendor's wrapper around it (.mud-menu-activator) carries
    // role="button", but wires no click for a custom face (NsMenu.GetActivator).
    const OFFER_CONTROL_SELECTOR = ".ns-menu-activator, button:not([disabled]), a[href]:not([aria-disabled='true']), [role='button']:not(.mud-menu-activator):not([aria-disabled='true'])";

    // In document order, without a disabled one and without one standing inside another, which
    // would be the same row twice.
    function offerControls(offer) {
        const found = Array.from(offer.querySelectorAll(OFFER_CONTROL_SELECTOR))
            .filter(el => live(el) && el.closest("[disabled], [aria-disabled='true'], .mud-disabled") === null);

        return found.filter(el => !found.some(other => other !== el && other.contains(el)));
    }

    // The arrows' walk inside a lookup's offer (NsAutocomplete.Walk): lights the control at the
    // index, clamped to the last, and answers the index lit -- -1 for an offer that holds no
    // control, or for a negative index, which puts every light out. Only an open list draws its
    // offer, and only the focused box's list is open, so the one offer on the page is this one.
    // A data attribute and not a class: the renderer rewrites a class it wrote, never an
    // attribute it did not.
    function lightOffer(index) {
        const offer = document.querySelector(".ns-lookup-offer");

        if (!offer)
            return -1;

        const controls = offerControls(offer);

        offer.querySelectorAll("[data-ns-lit]").forEach(el => el.removeAttribute("data-ns-lit"));

        if (index < 0 || controls.length === 0)
            return -1;

        const at = Math.min(index, controls.length - 1);

        controls[at].setAttribute("data-ns-lit", "true");

        return at;
    }

    // Enter on a lookup's reached offer presses its lit control, as a click on it does. A menu's
    // face is pressed by its click too (NsMenu's own toggle), never by a keystroke on the
    // vendor's wrapper: a keyboard opening arms the vendor's focus on the first row, which it
    // acts on at the first render that finds one, wherever the cursor stands by then. The page
    // hands the cursor in instead (enterOfferMenu).
    function pressOffer() {
        const control = document.querySelector(".ns-lookup-offer.ns-lookup-create-active [data-ns-lit]");

        if (!control)
            return;

        if (control.matches(".ns-menu-activator")) {
            const box = document.activeElement;
            const open = new Set(document.querySelectorAll(MENU_OPEN));

            activate(control);
            enterOfferMenu(box, open);
            return;
        }

        activate(control);
    }

    const MENU_OPEN = ".ns-menu-popover.mud-popover-open";

    // A pointer opening leaves the cursor in the lookup's box, so it goes to the first control of
    // the popover that opened, the search where there is one, and stays there while rows arrive:
    // only an arrow moves it onto them. The box reached the offer, so it is what Escape and Tab return to
    // (ui/keyboard.md): the vendor's own return is the face, which stands inside the lookup's
    // list and leaves the cursor on the body.
    async function enterOfferMenu(box, open) {
        const popover = await until(() => Array.from(document.querySelectorAll(MENU_OPEN)).find(el => !open.has(el)));

        if (!popover)
            return;

        const first = Array.from(popover.querySelectorAll(OFFER_MENU_STOP)).find(live);

        if (first && first !== document.activeElement)
            first.focus();

        if (!box || typeof box.focus !== "function" || box.getAttribute("data-ns-field") !== "true")
            return;

        const shut = () => !popover.isConnected || !popover.classList.contains("mud-popover-open");
        let returned = false;

        const onLeave = async e => {
            if (shut()) {
                document.removeEventListener("keydown", onLeave, true);
                return;
            }

            if ((e.key !== "Escape" && e.key !== "Tab") || !popover.contains(e.target))
                return;

            // Tab's own move would land on whatever follows the popover in the page, which no
            // hand reached; the cursor goes back to the box instead.
            if (e.key === "Tab")
                e.preventDefault();

            // A key an open thing inside the menu answered (ui/menus.md, the innermost wins)
            // leaves the menu open, and the cursor with it. The listener stays armed while this
            // one waits, so a second key pressed inside the wait is heard too; whichever wait
            // sees the menu shut first returns the cursor, and only that one.
            if (!await until(shut) || returned)
                return;

            returned = true;
            document.removeEventListener("keydown", onLeave, true);

            if (!box.isConnected)
                return;

            box.focus();

            // focus() brings back whatever selection the box last held; the caret goes to the
            // end, so the key after carries the text on rather than replacing it.
            if (typeof box.setSelectionRange === "function")
                box.setSelectionRange(box.value.length, box.value.length);
        };

        document.addEventListener("keydown", onLeave, true);
    }

    const OFFER_MENU_STOP = "input:not([type='hidden']):not([disabled]), textarea:not([disabled]), .mud-menu-item:not(.mud-disabled), button:not([disabled]), a[href]";

    // What a key opens a menu from: a trigger (its button, or the wrapper around a face of its own)
    // and a submenu's row, which Arrow Right opens too.
    const MENU_TRIGGER = ".ns-menu-keys > .mud-menu > .mud-menu-activator, .ns-menu-keys > .mud-menu > .mud-menu-button-activator, .ns-menu-keys > .mud-menu > .mud-menu-icon-button-activator";
    const SUBMENU_ROW = ".mud-menu-sub-menu-activator";

    // A menu a key opened is handed the cursor by the vendor only where it holds a row, so one
    // whose body is a field alone (a submenu holding a lookup, a menu that is its own search)
    // would open with the cursor left on its trigger, a parent menu's arrows still walking under
    // it. The cursor goes to its first control instead, and an Escape that closes the menu puts
    // it back on the trigger or row it was opened from, as the vendor does for a menu of rows.
    function onMenuKeyDown(e) {
        if (e.defaultPrevented || e.isComposing || !(e.target instanceof Element))
            return;

        const opens = e.key === "Enter" || e.key === " ";
        const trigger = opens ? e.target.closest(`${MENU_TRIGGER}, ${SUBMENU_ROW}`)
            : e.key === "ArrowRight" ? e.target.closest(SUBMENU_ROW)
            : null;

        if (!trigger || trigger.getAttribute("aria-expanded") === "true")
            return;

        // The cursor moves only once the key that opened the menu is up, however long it is held:
        // a lookup answers Enter's key UP by opening its list, so the cursor arriving before it
        // would open one. A window losing focus takes the key up with it.
        const released = new Promise(resolve => {
            const release = up => {
                if (up.type === "blur" || up.key === e.key) {
                    document.removeEventListener("keyup", release, true);
                    window.removeEventListener("blur", release);
                    resolve();
                }
            };

            document.addEventListener("keyup", release, true);
            window.addEventListener("blur", release);
        });

        enterKeyedMenu(trigger, new Set(document.querySelectorAll(MENU_OPEN)), released);
    }

    async function enterKeyedMenu(trigger, open, released) {
        const popover = await until(() => Array.from(document.querySelectorAll(MENU_OPEN)).find(el => !open.has(el)));

        if (!popover || Array.from(popover.querySelectorAll(".mud-menu-item")).some(live))
            return;

        const first = Array.from(popover.querySelectorAll(OFFER_MENU_STOP)).find(live);

        const shut = () => !popover.isConnected || !popover.classList.contains("mud-popover-open");

        if (!first)
            return;

        await released;

        if (shut() || !first.isConnected)
            return;

        first.focus();

        let returned = false;

        const onEscape = async ev => {
            if (shut()) {
                document.removeEventListener("keydown", onEscape, true);
                return;
            }

            if (ev.key !== "Escape" || !popover.contains(ev.target))
                return;

            // An open thing inside the menu that answered the key leaves the menu open (ui/menus.md,
            // the innermost wins), and the listener armed for the next one.
            if (!await until(shut) || returned)
                return;

            returned = true;
            document.removeEventListener("keydown", onEscape, true);

            if (trigger.isConnected)
                trigger.focus();
        };

        document.addEventListener("keydown", onEscape, true);
    }

    document.addEventListener("keydown", onMenuKeyDown, true);

    function onChordKeyDown(e) {
        if (e.defaultPrevented || e.isComposing)
            return;

        const chord = chordOf(e);

        if (chord === null)
            return;

        // Ctrl+S opens the browser's own "save this page" dialog, and an app that answers the
        // chord must never let that open behind its save -- nor on a screen with no form at
        // all, where offering to file the HTML of a page is nobody's intention. Every other
        // chord keeps its default until something actually answers it.
        if (chord === "Ctrl+S")
            e.preventDefault();

        if (CHORDS.find(c => c.chord === chord).character && typing())
            return;

        if (chord === "Esc" && escaped(e))
            return;

        const target = chordTarget(chord);

        if (!target)
            return;

        e.preventDefault();
        activate(target);
    }

    document.addEventListener("keydown", onChordKeyDown, true);

    // THE "?" SHEET's one source: the claims that are on screen at the instant it is asked,
    // which is the same set the dispatcher above would answer from -- so there is no list of
    // shortcuts for anybody to keep in step with a screen, here either. Each line is the
    // declaring control's OWN word, already drawn in the install's language, and the group is
    // where that control stands rather than anything it declares.
    //
    // Shaped as the three groups and not as a flat list with a label on each: the sheet's
    // headings are the house's and in its order, and a fourth group is not a thing this can
    // hand back. Deduplicated by the pair, because every row of a grid claims the same F2 and a
    // sheet saying so twenty times says nothing.
    function chords() {
        const groups = { navigation: [], forms: [], grids: [] };

        for (const el of document.querySelectorAll("[data-ns-keys]")) {
            if (!live(el))
                continue;

            const keys = el.getAttribute("data-ns-keys") || "";
            const act = actOf(el);

            if (keys.length === 0 || act.length === 0)
                continue;

            // A grid stands INSIDE a form, so the narrower seat is asked first.
            const group = el.closest(".ns-cells") ? groups.grids
                : el.closest("form") ? groups.forms
                : groups.navigation;

            if (!group.some(line => line.keys === keys && line.act === act))
                group.push({ keys, act });
        }

        return groups;
    }

    // The control's own word for what it does. data-ns-whisper is the bubble's "Word (Chord)"
    // and the word is what stands in front of the key; aria-label is the name every glyph-only
    // control carries anyway. A BOX has no word of its own and is named by its label -- the one
    // the person reads beside it, which is the placeholder where there is no label.
    function actOf(el) {
        const whispered = el.getAttribute("data-ns-whisper");
        const named = el.getAttribute("aria-label");

        if (whispered) {
            // The key is cut off the end, and only where there is a key to cut: the same
            // attribute is now written whether or not the control claims a chord, and a Label
            // that ends in brackets of its own is a word, not a chord. A control that DECLARED
            // the chord is the only one whose trailing "(...)" the house appended.
            const cut = el.hasAttribute("data-ns-keys") && whispered.endsWith(")")
                ? whispered.lastIndexOf(" (")
                : -1;

            return (cut > 0 ? whispered.slice(0, cut) : whispered).trim();
        }

        if (named)
            return named.trim();

        if (el.matches("input, textarea"))
            return (el.labels?.[0]?.textContent || el.getAttribute("placeholder") || "").trim();

        return (el.textContent || "").trim();
    }

    // THE WHISPER (ns-mud.css, ".ns-whisper"): the long form of something already on screen,
    // or the whole name of a control that draws none. One element in the browser's TOP LAYER,
    // placed from here, because all three of the bubble's rules are facts only the document can
    // state and none of them can be kept by drawing it inside the control it names: a bubble
    // inside the control is clipped by the nearest scrolling ancestor (NsPanel's own content
    // box), it extends that ancestor's scrollable area for as long as it shows,
    // and it paints in the control's stacking context, which is under the panel beside it.
    // The top layer answers all three at once -- nothing clips it, it is in no
    // scroll box to grow, and it is over every dialog and drawer without naming a z-index that
    // has to outrank theirs.
    //
    // THE DELAY IS THE WHOLE OF THE BUBBLE'S TIMING under a pointer or a keyboard, here and
    // nowhere else: a name that opens on the way past is noise, so it opens only after a steady
    // dwell and closes the instant anything else happens. A finger's tap on a chip is the one
    // exception (THE TAP, below). pointerenter does not bubble, so the capture phase is the only way
    // one document listener reaches every trigger; focusin bubbles and answers for the keyboard,
    // with :focus-visible telling a keyboard's focus from the one a press left behind.
    const WHISPER_DELAY = 2500;
    const WHISPER_GAP = 4;

    // Which controls may whisper: the ones that declared the text to say (NsButton, NsLink,
    // NsSubmit, NsClose, NsChip, NsTooltip), plus the four faces the VENDOR draws, where nothing
    // of ours can put an attribute and the accessible name is the whole of what there is to say
    // anyway -- a menu's icon face, a lookup's end adornment, a text field's camera and a table
    // pager's arrows (a disabled arrow takes no hit and no Tab, so it opens nothing) -- and any
    // boxed face with a label span, whose word is its own text when it declared none (a filter's
    // submit, a submit's ChildContent with no Label): only a cut one has anything to add. That
    // last one is asked in script (whispers) and never as :has() in the list: an engine without
    // :has() throws on the whole list, on every element the pointer enters.
    const WHISPER_SELECTOR = '[data-ns-whisper]:not([data-ns-whisper=""]), .ns-menu > .mud-icon-button[aria-label]:not([aria-label=""]), .mud-autocomplete .mud-input-adornment-icon-button[aria-label]:not([aria-label=""]), .ns-camera-field .mud-input-adornment-icon-button[aria-label]:not([aria-label=""]), .ns-table .mud-table-pagination-actions .mud-icon-button[aria-label]:not([aria-label=""])';

    // THE TAP: a finger has no hover, so on touch a chip that declares data-ns-whisper-tap
    // (NsChip, and only it) opens its whisper on the tap itself, with no dwell, and the bubble's
    // sentence is a link to the chip's own href when it has one -- the toggletip, where the
    // first touch shows what a hover would have. Touch is the PRESS's pointerType and never a
    // media query: a touchscreen laptop driven by a mouse is a mouse. The tap that opens it does
    // not navigate (the sentence would go before it was read); a second tap on the chip or one
    // anywhere outside closes it, and so does every exit below. The chip's close button is
    // never the tap: it removes the chip.
    const WHISPER_TAP_SELECTOR = "[data-ns-whisper-tap]";

    let whisperBubble = null;
    let whisperTarget = null;
    let whisperTimer = 0;
    let whisperTapped = null;
    let pressedByTouch = false;

    function whisperText(el) {
        const declared = el.getAttribute("data-ns-whisper") || el.getAttribute("aria-label");

        if (declared)
            return declared.trim();

        const label = buttonLabel(el);

        return label ? label.textContent.replace(/\s+/g, " ").trim() : "";
    }

    function buttonLabel(el) {
        return el.querySelector(":scope > .mud-button-label > .ns-button-label")
            || el.querySelector(":scope.ns-segment > .ns-button-label");
    }

    function whispers(el) {
        return el.matches(WHISPER_SELECTOR) || (el.matches(".mud-button-root") && !!buttonLabel(el));
    }

    function whisperTrigger(target) {
        for (let el = target; el; el = el.parentElement) {
            if (whispers(el))
                return el;
        }

        return null;
    }

    // THE DOUBLE CARTEL IS DERIVED, never gated: a bubble repeating a word the control already
    // draws is the one thing the whisper must never be, and whether that word is on screen is a
    // question about the RENDERED control. innerText answers it for a label a container query
    // hid, one the footer's emphasis ladder hid, and one that was never written, with no
    // breakpoint restated anywhere and nothing to keep in step. Case-folded because a vendor
    // button uppercases its own label in CSS and innerText reports what is painted. A label the
    // stylesheet cut short in "…" still reports its whole text, so the control's own label span is
    // asked whether it was cut — and, where a key cap rides in it, whether the cut reached the
    // word or took the key alone.
    function whisperAdds(el, text) {
        const label = buttonLabel(el);
        const cap = el.querySelector(".ns-chord");

        if (label && label.scrollWidth > label.clientWidth && wordCut(label, cap))
            return true;

        const shown = (el.innerText || "").replace(/\s+/g, " ").trim();

        // A key cap on the face already says the "(Chord)" the bubble would add, so the word in
        // front of it is all there is left to compare. Its key is painted content, which
        // innerText never reports.
        if (cap && cap.getClientRects().length > 0)
            return shown.toLocaleLowerCase() !== actOf(el).toLocaleLowerCase();

        return shown.toLocaleLowerCase() !== text.toLocaleLowerCase();
    }

    // A span that overflows cut its word unless a painted key cap is what spilled. The cap is an
    // atomic inline, so the ellipsis hides it whole and then needs its own width after the word:
    // the word survives only where its end plus the "…" still fits inside the span's content box.
    function wordCut(label, cap) {
        if (!cap || cap.getClientRects().length === 0)
            return true;

        const word = document.createRange();
        word.setStart(label, 0);
        word.setEndBefore(cap);

        const style = getComputedStyle(label);
        const box = label.getBoundingClientRect();
        const spoken = word.getBoundingClientRect();
        const dots = ellipsisWidth(style.font);

        if (style.direction === "rtl")
            return spoken.left - dots < box.left + parseFloat(style.borderLeftWidth) + parseFloat(style.paddingLeft);

        return spoken.right + dots > box.right - parseFloat(style.borderRightWidth) - parseFloat(style.paddingRight);
    }

    let ellipsisPen = null;

    function ellipsisWidth(font) {
        ellipsisPen = ellipsisPen || document.createElement("canvas").getContext("2d");
        ellipsisPen.font = font;

        return ellipsisPen.measureText("…").width;
    }

    // "manual", never "auto": an auto popover joins the browser's own light-dismiss stack, and
    // opening one closes every auto popover that is not its ancestor -- a bubble naming a button
    // inside an open menu would take the menu down with it.
    //
    // isConnected and not merely "have I built one": the box is appended to the BODY, and a body
    // the router replaced wholesale takes it with it. showPopover on a detached element throws,
    // so the question is asked every time rather than once at startup.
    function whisperBox() {
        if (whisperBubble && whisperBubble.isConnected)
            return whisperBubble;

        whisperBubble = null;

        whisperBubble = document.createElement("div");
        whisperBubble.className = "ns-whisper";
        whisperBubble.setAttribute("role", "presentation");

        if ("popover" in whisperBubble)
            whisperBubble.popover = "manual";

        document.body.appendChild(whisperBubble);

        return whisperBubble;
    }

    function openWhisper(el, tapped) {
        const text = whisperText(el);

        if (!el.isConnected || text.length === 0 || !whisperAdds(el, text))
            return;

        const box = whisperBox();
        const href = tapped === true && el.matches("a[href]:not(.mud-disabled)") ? el.getAttribute("href") : null;

        if (href) {
            const link = document.createElement("a");

            link.href = href;
            link.textContent = text;
            box.replaceChildren(link);
        } else {
            box.textContent = text;
        }

        box.classList.toggle("ns-whisper-tap", tapped === true);
        box.classList.add("ns-whisper-open");

        if (typeof box.showPopover === "function" && !box.classList.contains("ns-whisper-shown")) {
            box.showPopover();
            box.classList.add("ns-whisper-shown");
        }

        placeWhisper(el, box);
    }

    // Down is the general case and the flip is for the control with no room under it -- a flip
    // and never a squeeze: the bubble is measured where it already stands, so nothing is grown
    // to make it fit. Both axes are clamped to the viewport afterwards, which is what answers
    // for a control at the very edge of the window.
    function placeWhisper(el, box) {
        const anchor = el.getBoundingClientRect();
        const bubble = box.getBoundingClientRect();
        const below = anchor.bottom + WHISPER_GAP;
        const top = below + bubble.height > window.innerHeight - WHISPER_GAP
            ? anchor.top - WHISPER_GAP - bubble.height
            : below;
        const left = anchor.left + (anchor.width - bubble.width) / 2;

        box.style.top = `${clamp(top, WHISPER_GAP, window.innerHeight - bubble.height - WHISPER_GAP)}px`;
        box.style.left = `${clamp(left, WHISPER_GAP, window.innerWidth - bubble.width - WHISPER_GAP)}px`;
    }

    function clamp(value, low, high) {
        return Math.max(low, Math.min(value, Math.max(low, high)));
    }

    function closeWhisper() {
        clearTimeout(whisperTimer);
        whisperTimer = 0;
        whisperTarget = null;
        whisperTapped = null;

        if (!whisperBubble)
            return;

        whisperBubble.classList.remove("ns-whisper-open", "ns-whisper-tap");

        if (whisperBubble.classList.contains("ns-whisper-shown")) {
            whisperBubble.classList.remove("ns-whisper-shown");

            if (whisperBubble.isConnected) {
                whisperBubble.hidePopover();
            }
        }
    }

    // Only a tapped bubble is ever under a pointer or a focus -- the hover one takes no hits --
    // and arriving in it is reading it, never leaving the chip.
    function inWhisper(node) {
        return !!whisperBubble && whisperBubble.classList.contains("ns-whisper-tap")
            && node instanceof Node && whisperBubble.contains(node);
    }

    // The chip a touch tap opens: one that declares the tap and has a sentence to add (the
    // double cartel gates the tap as it gates the dwell), and never through its close button.
    function tapTrigger(target) {
        if (!target || typeof target.closest !== "function" || target.closest(".mud-chip-close-button"))
            return null;

        const el = target.closest(WHISPER_TAP_SELECTOR);

        if (!el || !whispers(el))
            return null;

        const text = whisperText(el);

        return text.length > 0 && whisperAdds(el, text) ? el : null;
    }

    function armWhisper(target, keyboard) {
        if (!target || typeof target.closest !== "function" || inWhisper(target))
            return;

        const el = whisperTrigger(target);

        if (el === whisperTarget)
            return;

        // A bubble never outlives the trigger the pointer left: arriving anywhere that whispers
        // nothing is the second witness to that, beside the leave above, and it is the one that
        // does not depend on a node Blazor replaced still being there to fire one.
        if (!el) {
            closeWhisper();

            return;
        }

        // A Tab run through a toolbar passes over a dozen controls and none of them is the one
        // being read, which is the same thing a pointer crossing the row says -- so the keyboard
        // takes the same dwell. A control still holding focus after its own click is not asking
        // for its name, which is what :focus-visible is read for, and it is asked of the element
        // that TOOK the focus rather than of the trigger: a trigger may CONTAIN the focusable
        // one (NsTooltip's host span, a chip whose close button is what Tab reaches), and a
        // wrapper is never itself :focus-visible.
        if (keyboard && !target.matches(":focus-visible"))
            return;

        closeWhisper();
        whisperTarget = el;
        whisperTimer = setTimeout(() => openWhisper(el), WHISPER_DELAY);
    }

    // A finger's enter and leave are the two ends of a tap, not a hover: the dwell is a
    // pointer's, and the tap is read from the press and the click below.
    document.addEventListener("pointerenter", e => {
        if (e.pointerType !== "touch")
            armWhisper(e.target, false);
    }, true);

    // An engine that cannot say :focus-visible throws on being asked, and cannot tell a keyboard's
    // focus from a press's: there the whisper is the pointer's alone.
    if (CSS.supports("selector(:focus-visible)"))
        document.addEventListener("focusin", e => armWhisper(e.target, true));

    // The pointer leaving the trigger, read in the capture phase for the same reason the enter
    // is: pointerleave does not bubble, and it fires on every ancestor the pointer left as well
    // as on the trigger itself, so the one that matters is recognised rather than assumed.
    document.addEventListener("pointerleave", e => {
        if (e.pointerType !== "touch" && whisperTarget && e.target instanceof Node && e.target.contains(whisperTarget))
            closeWhisper();
    }, true);

    // Any press closes the bubble -- what was pressed is opening, and the name of what pressed
    // it is not what anyone is reading -- save two that are not "outside": a press inside a
    // tapped bubble is its link being reached, and a touch press on the chip whose bubble is
    // open is the second tap, which the click closes.
    document.addEventListener("pointerdown", e => {
        pressedByTouch = e.pointerType === "touch";

        if (inWhisper(e.target) || (pressedByTouch && whisperTapped && tapTrigger(e.target) === whisperTapped))
            return;

        closeWhisper();
    }, true);

    // The tap itself. The click is where it is read, not the press, so a finger that starts a
    // scroll opens nothing. A keyboard's click says pointerType "" and is never a tap; any
    // other takes its own word or its press's, for an engine that reports a tap's click as a
    // mouse's or reports no pointerType at all. Stopped here, in the capture phase at the
    // document, the click reaches neither the chip's own anchor nor Blazor's router; a click on
    // the bubble's link runs first and closes the bubble after it.
    document.addEventListener("click", e => {
        if (inWhisper(e.target)) {
            setTimeout(closeWhisper);

            return;
        }

        const touch = e.pointerType === "touch" || (e.pointerType !== "" && pressedByTouch);
        const chip = touch ? tapTrigger(e.target) : null;

        if (!chip) {
            closeWhisper();

            return;
        }

        e.preventDefault();
        e.stopPropagation();

        if (chip === whisperTapped) {
            closeWhisper();

            return;
        }

        closeWhisper();
        whisperTapped = chip;
        openWhisper(chip, true);
    }, true);

    // Every other exit, and with the press and the click above these are all of them: a key, a
    // scroll ANYWHERE -- the bubble is placed against a rectangle that just moved, and a tooltip
    // that follows a scroll is a tooltip nobody asked for a second time -- and the window losing
    // the pointer or changing size.
    for (const exit of ["pointercancel", "keydown", "wheel"])
        document.addEventListener(exit, closeWhisper, true);

    document.addEventListener("keydown", () => {
        pressedByTouch = false;
    }, true);
    document.addEventListener("scroll", closeWhisper, { capture: true, passive: true });
    document.addEventListener("focusout", e => {
        if (!inWhisper(e.relatedTarget))
            closeWhisper();
    }, true);
    window.addEventListener("blur", closeWhisper);
    window.addEventListener("resize", closeWhisper);
    // The candidate `focusFirst` is about to call .focus() on, for the one capture-phase
    // listener below to recognise and swallow -- never read outside that listener.
    let suppressOpenFor = null;

    // MudAutocomplete's own input wires OnFocusAsync to `@onfocus` (MudBlazor 9.10.0), and
    // Blazor registers "focus" -- unlike "focusin" -- as one of its non-bubbling events: instead
    // of delegating from the bubble phase like a click, it listens on `document` WITH CAPTURE
    // (blazor.*.js's own EventDelegator), the instant a component with an `@onfocus` handler
    // first renders. That capture listener fires during the CAPTURING phase, before the event
    // ever reaches the input -- a listener on the input itself, capture or not, only runs at
    // AT_TARGET, strictly after. The only way to run first is another `document` capture
    // listener registered before Blazor's own, so this one is added once, unconditionally, by
    // this script tag -- which NsApp.razor places ahead of blazor.*.js in <head> -- rather than
    // lazily inside focusFirst: Blazor's lazy listener does not exist yet the first time any
    // focus fires on this page, and document.addEventListener runs listeners on the same
    // node+phase in registration order (a `focusin` swallow could not touch
    // this, because `focusin` fires after "focus" already opened the popover).
    document.addEventListener("focus", function (e) {
        if (e.target === suppressOpenFor) {
            suppressOpenFor = null;
            e.stopImmediatePropagation();
        }
    }, true);

    // Select-on-focus: a field marks itself (NsFieldBase, SelectOnFocus) and focusin, which
    // bubbles, reaches this one listener -- no inline handler, so the CSP needs no 'unsafe-inline'.
    document.addEventListener("focusin", e => {
        const t = e.target;
        if (t && typeof t.select === "function" && t.getAttribute("data-ns-select-on-focus") === "true")
            t.select();
    });

    // A lookup holding a value (NsAutocomplete, data-ns-held: the value's reading) is replaced
    // whole by the key that lands on it: a Delete or Backspace empties the box in one press and a
    // typed character -- a reader's first included -- starts a new term. The vendor selects the
    // reading on focus; a click that placed the caret since has undone that, so the box is
    // selected again before the key's default action. What the emptied box means is the field's
    // to decide when it is left. Only while the box still reads exactly the held value: a term
    // being edited keeps the caret it has. A keydown that is a plain Event (autofill's, a password
    // manager's) carries no key and passes.
    document.addEventListener("keydown", e => {
        const t = e.target;

        if (e.defaultPrevented || e.ctrlKey || e.metaKey || e.altKey || e.isComposing || typeof e.key !== "string" || !(t instanceof HTMLInputElement))
            return;

        if (e.key !== "Delete" && e.key !== "Backspace" && e.key.length !== 1)
            return;

        const held = t.closest(".ns-lookup-keys[data-ns-held]");

        if (held && t.value === held.getAttribute("data-ns-held"))
            t.select();
    }, true);

    // A text an Enter left in a lookup with nothing taken (NsAutocomplete, data-ns-unanswered) is
    // replaced by the next character typed: the box is emptied under it, and says so, before the
    // key's default action, so no render has to write over a burst. A gesture of somebody editing
    // the text takes the mark off instead; the field hears the same ones (Edits) and stops
    // rendering it.
    const UNANSWERED = "data-ns-unanswered";

    function unansweredAround(t) {
        return t instanceof HTMLInputElement ? t.closest(`.ns-lookup-keys[${UNANSWERED}]`) : null;
    }

    function editsText(e) {
        return ["Backspace", "Delete", "ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "Home", "End"].includes(e.key)
            || ((e.ctrlKey || e.metaKey) && (e.key === "a" || e.key === "A"));
    }

    document.addEventListener("pointerdown", e => {
        unansweredAround(e.target)?.removeAttribute(UNANSWERED);
    }, true);

    document.addEventListener("keydown", e => {
        const t = e.target;
        const field = unansweredAround(t);

        if (!field || e.defaultPrevented || e.isComposing || typeof e.key !== "string")
            return;

        if (editsText(e)) {
            field.removeAttribute(UNANSWERED);

            return;
        }

        if (e.ctrlKey || e.metaKey || e.altKey || e.key.length !== 1 || t.value !== field.getAttribute(UNANSWERED))
            return;

        field.removeAttribute(UNANSWERED);
        t.value = "";
        t.dispatchEvent(new Event("input", { bubbles: true }));
    }, true);

    // A lookup in its no-value mode (NsAutocomplete, OnPick) ends an entry at every line break of
    // a text inserted or pasted into its box, as a reader's Enter ends one. A one-line input turns
    // the break into a space before the field reads its value, so the insertion is read here,
    // before it lands: the box's text with the insertion in its place is handed to the field,
    // breaks included, and the input is left as it was for the field to empty.
    const lineFields = new WeakMap();

    function lineEntries(field, reader) {
        lineFields.set(field, reader);
    }

    document.addEventListener("beforeinput", e => {
        const t = e.target;

        if (e.defaultPrevented || e.isComposing || !(t instanceof HTMLInputElement))
            return;

        const text = e.data ?? (e.dataTransfer ? e.dataTransfer.getData("text/plain") : null);

        if (!text || !/[\r\n]/.test(text))
            return;

        const field = t.closest(".ns-lookup-keys");
        const reader = field && lineFields.get(field);

        if (!reader)
            return;

        e.preventDefault();

        const start = t.selectionStart ?? t.value.length;
        const end = t.selectionEnd ?? start;

        reader.invokeMethodAsync("Insert", t.value.slice(0, start) + text + t.value.slice(end)).catch(() => { });
    }, true);

    // The first editable control inside a freshly opened create form, so the person can type
    // at once instead of clicking into the page first. Scoped to the form's own id rather than
    // asked of `document` because a surface can hold more than one form (an aside over the main
    // page) and only the one that just opened owns this gesture. A hidden candidate -- a field
    // on a tab NsTabs has not switched to (`display:none`, never removed from the DOM) -- is
    // skipped by its own offsetParent rather than focused invisibly, and a field the screen
    // LOCKED (Editar Persona's Tipo) the same way a disabled one already was.
    //
    // What says "locked" is aria-readonly, which NsFieldBase writes for every read-only field
    // and nothing else writes -- NOT the plain `readonly` attribute, because a select's own
    // input carries that unconditionally: the vendor paints the chosen value into a text input
    // nobody types into, and a form whose first field is a select is exactly the shape the
    // cursor was walking past.
    //
    // One answer to "a box the cursor may be put in", shared with the grid's own move: both are
    // placing a cursor in somebody's field, and two selectors would drift apart on the next
    // reason to skip a box.
    const TYPABLE = 'input:not([type="hidden"]):not([disabled]):not([aria-readonly="true"]), select:not([disabled]), textarea:not([disabled]):not([aria-readonly="true"])';

    function focusFirst(formId) {
        const root = document.getElementById(formId);
        if (!root)
            return;

        for (const candidate of root.querySelectorAll(TYPABLE)) {
            if (candidate.offsetParent === null)
                continue;

            place(candidate);

            // A popup's own focus trap places the cursor on the non-interactive fallback div it
            // wraps the dialog in, and it does that AFTER this call -- the field takes the cursor
            // and loses it in the same tick, which is the overlay div the sweep reported for
            // Conectar un Calendario (ours, then Blazor's FocusAsync for the trap). The vendor's DefaultFocus option does not withdraw that
            // gesture -- measured, None behaves as Element does. The next frame is after the
            // trap, so the cursor is taken back there, once -- but ONLY from the trap's own
            // landing place, never from a control.
            //
            // That frame is not the 16ms it reads as: measured in Chromium against a real host,
            // the aside's render leaves it 490-640ms wide, which is a person's whole reach for
            // the box they are aiming at. Taking the cursor back off a box the hand had already
            // reached handed the graduation being typed to the lookup it was taken back to --
            // which opens its list on the TEXT, not on the focus the swallow above covers, so
            // "Crear Medico..." stood over a form nobody had touched it in.
            requestAnimationFrame(function () {
                if (!reached(document.activeElement))
                    place(candidate);
            });

            return;
        }
    }

    // Whether the cursor is somewhere a gesture could have put it. The focus trap's fallback div
    // is not: it is a div with a tabindex and nothing a person can aim at, which is what makes it
    // tellable from the box, the picker or the button a hand reaches for. Asked of the shapes a
    // click can focus rather than of [tabindex] alone, because that is what the trap's own
    // landing place carries too.
    function reached(el) {
        return el !== null
            && typeof el.matches === "function"
            && el.matches('input, select, textarea, button, a[href], [contenteditable="true"]');
    }

    // Only a MudAutocomplete's own input wires OpenOnFocus and reacts to THIS focus exactly like
    // a click, opening its popover over the page.
    // stopImmediatePropagation on the listener above halts the WHOLE dispatch, capture through
    // target, not just Blazor's own listener -- arming it for a plain field would suppress
    // `focus` handlers it has no reason to lose, for a popover it never opens. `.focus()`
    // dispatches its events synchronously, so the flag set right before it
    // is read and cleared by the listener above before this call returns; nothing is left armed
    // for a focus that happens not to fire (the candidate was already the active element).
    //
    // role="combobox" alone is not that shape -- a select publishes it too
    // (NsComboboxExpandedMarkTests, which is why onDocumentKeyDown above reads it) and opens on a
    // mousedown, not on a focus. aria-autocomplete is the word that tells the box that SEARCHES
    // from the box that is merely chosen from: "list" against "none".
    function place(candidate, options) {
        if (candidate.getAttribute("aria-autocomplete") === "list")
            suppressOpenFor = candidate;

        candidate.focus(options);
        suppressOpenFor = null;
    }

    // What marks a field the form refused: the input itself says aria-invalid, and a field with
    // no input of its own (a choice drawn as boxes) carries the vendor's error class on the words
    // under it. The vendor stamps that class on several nested nodes of one field, so the first
    // match in document order is the field's outermost node, and the box inside it is the field.
    const REFUSED = '[aria-invalid="true"], .mud-input-error';

    // The words that say what is wrong: the vendor draws them under the box, inside the field's
    // own control, and a field with no input of its own (NsFieldRefusal) is those words itself.
    const REFUSAL_WORDS = '.mud-input-helper-text';

    function refusalWords(mark) {
        if (mark.matches(REFUSAL_WORDS))
            return mark;

        return (mark.closest('.mud-input-control') || mark).querySelector(REFUSAL_WORDS);
    }

    // A refused submit answers where the refusal stands: the first field in error is brought into
    // view and handed the cursor, or the press reads as doing nothing when the field sits below the
    // fold. The marks are drawn by the render the C# side calls this after, and a vendor input
    // that re-renders itself off the validation event may land one frame later, so an empty
    // answer is asked once more on the next frame.
    function focusRefused(formId, again) {
        const root = document.getElementById(formId);
        if (!root)
            return;

        for (const mark of root.querySelectorAll(REFUSED)) {
            if (mark.offsetParent === null)
                continue;

            const box = mark.matches(TYPABLE) ? mark : mark.querySelector(TYPABLE);

            reveal(box && box.offsetParent !== null ? box : mark, refusalWords(mark));

            if (box && box.offsetParent !== null)
                place(box, { preventScroll: true });

            return;
        }

        if (!again)
            requestAnimationFrame(function () { focusRefused(formId, true); });
        else
            revealTab(root);
    }

    // Every refused field stands on a tab that does not show, and the mark on that tab's header is
    // the whole answer: the first one comes into view. The header is the one drawn, so where strips
    // nest it is the outermost hidden panel's. Where the strip scrolls to is its component's to
    // keep (NsTab), which hears the event on the panel; the boxes around the strip are moved here.
    function revealTab(root) {
        for (const mark of root.querySelectorAll(REFUSED)) {
            for (let panel = mark.closest('[role="tabpanel"]'); panel; panel = panel.parentElement.closest('[role="tabpanel"]')) {
                const header = document.getElementById(panel.getAttribute("aria-labelledby"));
                if (!header || header.offsetParent === null || header.getAttribute("aria-selected") === "true")
                    continue;

                reveal(header);
                panel.dispatchEvent(new CustomEvent("nsreveal", { bubbles: true }));
                return;
            }
        }
    }

    // Scrolls every box between the element and the first fixed-position ancestor, and the page
    // only where there is none. A dialog is that fixed ancestor: its own content scrolls to the
    // field and the page behind it never moves -- which scrollIntoView and a plain focus() do not
    // promise, since both may scroll every ancestor up to the document. What is brought into view
    // is the element together with the words drawn under it: a box in view whose refusal stands
    // past the scroller's edge (under a panel's footer) is a red field with no reason.
    function reveal(el, words) {
        const page = document.scrollingElement || document.documentElement;

        for (let box = el.parentElement; box && box !== page && box !== document.body; box = box.parentElement) {
            const style = getComputedStyle(box);

            if (/(auto|scroll|overlay)/.test(style.overflowY) && box.scrollHeight > box.clientHeight)
                center(el, words, box.getBoundingClientRect(), function (by) { box.scrollTop += by; });

            if (style.position === "fixed")
                return;
        }

        center(el, words, { top: 0, bottom: window.innerHeight, height: window.innerHeight }, function (by) { window.scrollBy(0, by); });
    }

    // Where the two do not fit the frame together, the box's top is kept in it: the cursor's
    // place outranks the end of its sentence.
    function center(el, words, frame, scroll) {
        const rect = el.getBoundingClientRect();
        const tail = words && words.offsetParent !== null ? words.getBoundingClientRect() : null;
        const top = tail ? Math.min(rect.top, tail.top) : rect.top;
        const bottom = tail ? Math.max(rect.bottom, tail.bottom) : rect.bottom;
        if (top >= frame.top && bottom <= frame.bottom)
            return;
        const height = bottom - top;
        scroll(height > frame.height ? rect.top - frame.top : top - frame.top - (frame.height - height) / 2);
    }

    // What the router (NsArrivalFocus) hands the cursor to on a navigation's arrival: the first
    // element on screen carrying the marker a field's own AutoFocus writes (NsFieldBase), and
    // only the screen's own name where there is none -- the h1 its title row draws (NsTitleBar),
    // which carries tabindex -1 precisely so this call can land on it. Never a comma selector,
    // because querySelector answers the first match in DOCUMENT ORDER and the screen's name
    // always comes before whatever a screen marks, so the marker would lose the one selector
    // list that tried both.
    //
    // A marker rendered after this very call -- a list still reading, a tab's panel, a form
    // whose fields wait on its first read -- is not yet a lost cause: this watches for it (a
    // MutationObserver) rather than reading the DOM once and giving up, which is what left a
    // focus fired at the box's own first render (FocusOnRender, NsTextFieldBase) unable to
    // reach it in the first place -- and why that one, reading no pointer and no arrival, is a
    // mechanism of its own rather than this pass. The screen's name takes the cursor after
    // ARRIVAL_FALLBACK_WAIT_MS, provisionally: a read on a loaded machine outlasts any fixed
    // wait, so the marker is watched for, and takes the cursor off that heading, until the next
    // arrival, a hand on the page (any of ARRIVAL_HAND) or ARRIVAL_MARKER_CEILING_MS.
    const ARRIVAL_MARK = '[data-ns-arrival-focus]:not([disabled]):not([aria-readonly="true"])';
    const ARRIVAL_FALLBACK_WAIT_MS = 1000;
    const ARRIVAL_MARKER_CEILING_MS = 10000;
    const ARRIVAL_HAND = ["pointerdown", "keydown", "wheel", "touchstart"];

    let arrivalStop = null;

    function arrivalFocus(fallbackSelector) {
        stopArrival();

        // A touch screen's keyboard rises the instant a TEXT BOX takes focus, over the very
        // list the cursor was handed to see -- a device with a physical keyboard, or a pointer
        // that only hovers over one (a mouse, a trackpad), never pays that cost. The cost is
        // the box's, not the arrival's: a heading raises no keyboard, so a coarse pointer skips
        // the marker's pass alone and the screen's name still takes the cursor, which is how a
        // screen reader on a phone hears the page it just landed on (ui/focus.md, Touch).
        const marked = !window.matchMedia("(pointer: coarse)").matches;

        // Where the cursor stands as the arrival lands, which is the gesture that brought the
        // person here -- the link or the menu item they pressed, or nobody at all once the page
        // that held it is gone. It is what tells "untouched since we landed" from "a hand
        // reached for something of its own while we waited" below.
        const entry = document.activeElement;

        // The first, synchronous try always wins, exactly as the vendor's own unconditional
        // focus does; only from the moment this call starts WAITING does a hand that got there
        // first keep what it took (taken below).
        const present = marked ? findArrivalMarker() : document.querySelector(fallbackSelector);
        if (present) {
            land(present, marked);
            return;
        }

        // The heading this call itself handed the cursor to: still "untouched" for the marker
        // that renders after it.
        let fallback = null;
        let observer = null;
        let waited = false;

        const timer = setTimeout(function () {
            waited = true;
            if (taken()) {
                stopArrival();
                return;
            }

            fallback = document.querySelector(fallbackSelector);
            if (fallback)
                land(fallback, false);

            // Nothing left to wait for where the marker is not wanted, or where a hand already
            // ended the watch.
            if (!observer)
                stopArrival();
        }, ARRIVAL_FALLBACK_WAIT_MS);

        const ceiling = setTimeout(stopArrival, ARRIVAL_MARKER_CEILING_MS);

        if (marked) {
            observer = new MutationObserver(function () {
                const late = findArrivalMarker();
                if (!late)
                    return;

                stopArrival();

                // Between the marker not being there yet and it finally landing, a person may
                // have reached for something themselves -- the one window this call must never
                // win against, unlike its own first, synchronous try above.
                if (!taken())
                    land(late, true);
            });
            observer.observe(document.body, { childList: true, subtree: true });

            // A hand on the page ends the watch from the first moment of the wait, even where
            // it moved no focus -- a scroll, a press on bare page: taken() sees neither, and a
            // box taking the cursor seconds later scrolls to it. Inside the first second the
            // heading still lands; the marker no longer can.
            for (const type of ARRIVAL_HAND)
                document.addEventListener(type, hand, { capture: true, passive: true });
        }

        // A second navigation landing inside the wait stops this one before it starts its own
        // (stopArrival above), so this arrival's heading or late marker never steals the cursor
        // from whatever the newer arrival placed it on.
        arrivalStop = function () {
            clearTimeout(timer);
            unwatch();
        };

        function hand() {
            if (waited)
                stopArrival();
            else
                unwatch();
        }

        function unwatch() {
            clearTimeout(ceiling);

            if (observer) {
                observer.disconnect();
                observer = null;
            }

            for (const type of ARRIVAL_HAND)
                document.removeEventListener(type, hand, { capture: true });
        }

        // Asked as "has the cursor MOVED since we landed", not as reached()'s list of shapes a
        // click can focus: inside this window a tab strip's div, a clickable grid row or a
        // tree's node is a place a hand deliberately went and none of them is in that list,
        // while the link that brought the person here IS -- so the list answers backwards at
        // both ends. Nobody holding it (the page that held the gesture is gone) reads as
        // untouched, which is what keeps the arrival working for the ordinary navigation, and
        // so does the heading this call's own fallback landed on.
        // reached() stays what it is for focusFirst, whose question is a different one: whether
        // the cursor is on a control at all, or on the focus trap's own landing div.
        function taken() {
            const now = document.activeElement;

            return now !== null
                && now !== entry
                && now !== fallback
                && now !== document.body
                && now !== document.documentElement;
        }
    }

    // The marker is brought INTO VIEW the way any focus does: it is the box the person is about
    // to type in, and a list's search can sit below the fold on a short window. The screen's own
    // name is the opposite -- it draws no ring (ns-mud.css excludes tabindex -1), so scrolling to
    // it reveals nothing at all, and it stands at the top of the document, which is itself the
    // scroller (NsMainLayout gives the content no overflow of its own). Its pass also lands a
    // full second after the arrival (ARRIVAL_FALLBACK_WAIT_MS), and taken() does not see a wheel:
    // whatever the view moved to in that second -- the guide scrolling to the section a cold
    // /guide/{chapter}#{slug} names, a notch down a dashboard taller than the window -- is a
    // person's or a screen's own doing, and a scrolling focus would take it back to the top. A
    // late marker, which does scroll, never lands after such a hand: ARRIVAL_HAND ends its watch.
    function land(el, isMarker) {
        el.focus({ preventScroll: !isMarker });
    }

    function findArrivalMarker() {
        for (const candidate of document.querySelectorAll(ARRIVAL_MARK)) {
            if (candidate.offsetParent !== null)
                return candidate;
        }

        return null;
    }

    function stopArrival() {
        if (arrivalStop) {
            const stop = arrivalStop;
            arrivalStop = null;
            stop();
        }
    }

    // What the server reads off the request, read off the browser for the WebAssembly client:
    // userAgentData.mobile is the Sec-CH-UA-Mobile bit (Chromium only), answered in the header's
    // own form so DeviceProvider applies one rule to both sides. Synchronous on purpose: the
    // answer is owed on a component's first render.
    function device() {
        const data = navigator.userAgentData;
        const hint = data && typeof data.mobile === "boolean" ? (data.mobile ? "?1" : "?0") : "";
        return [hint, navigator.userAgent || ""];
    }

    // What this machine remembers: localStorage, so it survives the tab and belongs to the
    // browser profile rather than to whoever is signed in. The values are already-serialized
    // strings -- the C# side owns the shape, this side owns nothing but the store.
    //
    // The try/catch is not defensive noise: reading localStorage THROWS outright where storage
    // is disabled or the quota is full (private browsing, a locked-down kiosk), so without it
    // a machine that cannot remember could not render the screen either.
    function recall(key) {
        try {
            return window.localStorage.getItem(key);
        } catch {
            return null;
        }
    }

    function remember(key, value) {
        try {
            window.localStorage.setItem(key, value);
        } catch {
        }
    }

    // A file the C# side produced, handed to the browser as a download. The stream reference
    // arrives as an object with arrayBuffer(), so the bytes cross once and never as base64 --
    // which for a spreadsheet of fifty thousand rows is a third of the payload saved and a
    // string the size of the file not built.
    //
    // The anchor is in the document before it is clicked: a detached element's click is ignored
    // outright by Firefox. And revokeObjectURL is deferred rather than immediate -- Safari reads
    // the URL after the click returns, and revoking it in the same turn leaves the download
    // named and empty.
    async function download(name, type, data) {
        const url = URL.createObjectURL(new Blob([await data.arrayBuffer()], { type }));
        const anchor = document.createElement("a");

        anchor.href = url;
        anchor.download = name;
        anchor.style.display = "none";

        document.body.appendChild(anchor);
        anchor.click();
        anchor.remove();

        setTimeout(() => URL.revokeObjectURL(url), 10000);
    }

    // A table holding a Whole column cannot shrink it, so the row can outgrow its container
    // while the Breakpoint rungs (which measure the container, not the row) still show every
    // column. This sheds columns until the row fits: the widest Breakpoint first, rightmost
    // among equals, marking the header and every cell of the column data-ns-shed (ns-mud.css).
    // A Whole column with a Breakpoint is a candidate only after every other one, so a table
    // that fits without it keeps it. A column with no Breakpoint and the action column are never
    // candidates, and a table with no Whole cell, one drawn stacked as cards, or with a row open
    // for editing (which frees every column) sheds none.
    var shedRungs = ["sm", "md", "lg", "xl"];
    var shedWatched = new WeakSet();
    var shedQueued = new Set();
    var shedFrame = false;

    function shedRung(cell) {
        for (var i = shedRungs.length - 1; i >= 0; i--) {
            if (cell.classList.contains("d-c-" + shedRungs[i] + "-table-cell"))
                return i;
        }
        return -1;
    }

    function shedMark(table, columns, index, on) {
        table.querySelectorAll("tr").forEach(function (row) {
            var cell = row.children.length === columns ? row.children[index] : null;
            if (!cell)
                return;
            if (on)
                cell.setAttribute("data-ns-shed", "");
            else
                cell.removeAttribute("data-ns-shed");
        });
    }

    function fitColumns(root) {
        var table = root.querySelector("table");
        var head = table && table.querySelector("thead tr");
        releaseWords(root);
        if (!head)
            return;
        var columns = head.children.length;
        Array.prototype.forEach.call(head.children, function (cell, index) {
            if (cell.hasAttribute("data-ns-shed"))
                shedMark(table, columns, index, false);
        });
        shedColumns(root);
    }

    // Sheds on from the columns the table shows, restoring none; answers whether it shed any.
    function shedColumns(root) {
        var scroller = root.querySelector(".mud-table-container");
        var table = root.querySelector("table");
        var head = table && table.querySelector("thead tr");
        if (!scroller || !head)
            return false;
        var columns = head.children.length;
        var wholes = table.querySelectorAll("td.ns-col-whole");
        if (!wholes.length || root.classList.contains("ns-table-editing") || !head.getClientRects().length)
            return false;
        var whole = {};
        Array.prototype.forEach.call(wholes, function (cell) {
            whole[Array.prototype.indexOf.call(cell.parentNode.children, cell)] = true;
        });
        var candidates = [];
        Array.prototype.forEach.call(head.children, function (cell, index) {
            var rung = shedRung(cell);
            if (rung >= 0 && getComputedStyle(cell).display !== "none")
                candidates.push({ index: index, rung: rung, whole: whole[index] ? 1 : 0, cell: cell });
        });
        candidates.sort(function (a, b) {
            return a.whole - b.whole || b.rung - a.rung || b.index - a.index;
        });
        // Each batch reads every width it sheds by before it marks any, so it costs one layout
        // instead of one per column; the read that follows checks it, and only a row that still
        // overflows sheds another batch.
        var next = 0;
        while (next < candidates.length && scroller.scrollWidth > scroller.clientWidth) {
            var excess = scroller.scrollWidth - scroller.clientWidth;
            var batch = [];
            for (; next < candidates.length && excess > 0; next++) {
                excess -= candidates[next].cell.getBoundingClientRect().width;
                batch.push(candidates[next].index);
            }
            batch.forEach(function (index) {
                shedMark(table, columns, index, true);
            });
        }
        return next > 0;
    }

    function ownTable(root) {
        return root.querySelector(":scope > .mud-table-container > table");
    }

    // Every word of a table drawn as columns weighs in its columns' widths only after the shedding,
    // which reads the row without them: no column hides to keep a word whole.
    function releaseWords(root) {
        var table = ownTable(root);
        if (!table || !root.hasAttribute("data-ns-words"))
            return;
        root.removeAttribute("data-ns-words");
        Array.prototype.forEach.call(table.rows, function (row) {
            Array.prototype.forEach.call(row.cells, function (cell) {
                if (cell.hasAttribute("data-ns-wide")) {
                    cell.removeAttribute("data-ns-wide");
                    cell.style.removeProperty("--ns-word-room");
                }
            });
        });
    }

    function overflows(root) {
        var scroller = root.querySelector(".mud-table-container");
        return !!scroller && scroller.scrollWidth > scroller.clientWidth;
    }

    // The drawn cells of the first body row that spans no columns: one per column shown. None
    // where the rows are drawn as cards, whose lines wrap by their own rules.
    function wordCells(root) {
        var table = ownTable(root);
        var row = table && Array.prototype.find.call(table.rows, function (row) {
            return row.parentNode.tagName === "TBODY" && row.cells.length > 0
                && !row.querySelector(":scope > [colspan]") && row.getClientRects().length > 0;
        });
        if (!row)
            return [];
        var cells = Array.prototype.filter.call(row.cells, function (cell) { return cell.getClientRects().length > 0; });
        return cells.every(function (cell) { return getComputedStyle(cell).display === "table-cell"; }) ? cells : [];
    }

    // Keeps every word whole, and breaks only those the row has no room for. All the tables of a
    // frame are marked before the first is read, so those that fit cost one layout together.
    function fitWords(roots) {
        var drawn = roots.filter(function (root) { return wordCells(root).length > 0; });
        drawn.forEach(function (root) { root.setAttribute("data-ns-words", ""); });
        drawn.filter(overflows).forEach(breakWords);
    }

    // The row has no room for every word: the widest break first, and no more of them than it takes
    // for the rest to fit. A column holding one that breaks has its cells marked data-ns-wide
    // (ns-mud.css) and keeps the width of its widest word that does not.
    function breakWords(root) {
        var scroller = root.querySelector(".mud-table-container");
        var table = ownTable(root);
        var cells = wordCells(root);
        var measure = function () { return cells.map(function (cell) { return cell.offsetWidth; }); };
        table.style.width = "0";
        var whole = measure();
        root.removeAttribute("data-ns-words");
        var least = measure();
        root.setAttribute("data-ns-words", "");
        table.style.removeProperty("width");

        var columns = cells.map(function (cell, i) {
            var column = whole[i] <= least[i] ? [] : Array.prototype.map.call(table.rows, function (row) {
                return row.cells.length === cell.parentNode.cells.length ? row.cells[cell.cellIndex] : null;
            }).filter(function (other) { return other && other.tagName === "TD" && !other.hasAttribute("colspan"); });
            return { first: cell, cells: column, whole: whole[i], least: least[i], words: wordWidths(column, whole[i]) };
        });
        // What a column needs while no word wider than the limit counts.
        var floor = function (column, limit) {
            return column.whole <= limit ? column.whole : column.words.reduce(function (widest, word) {
                return word <= limit ? Math.max(widest, word) : widest;
            }, column.least);
        };
        // A pixel per column for what offsetWidth rounds away.
        var room = scroller.clientWidth - cells.length;
        var limits = Array.from(new Set(columns.reduce(function (all, column) { return all.concat(column.words); }, [0])))
            .sort(function (a, b) { return a - b; });
        var low = 0;
        for (var high = limits.length; high - low > 1;) {
            var middle = (low + high) >> 1;
            var needed = columns.reduce(function (sum, column) { return sum + floor(column, limits[middle]); }, 0);
            if (needed <= room)
                low = middle;
            else
                high = middle;
        }

        columns.forEach(function (column) {
            if (!column.cells.length || column.whole <= limits[low])
                return;
            column.cells.forEach(function (cell) { cell.setAttribute("data-ns-wide", ""); });
            column.first.setAttribute("data-ns-wide", "room");
            column.first.style.setProperty("--ns-word-room", floor(column, limits[low]) + "px");
        });
    }

    // The width each word of a column asks of it, its cell's padding included, and never more than
    // the column's own: a word that may break at a hyphen asks for less than its whole length. A
    // word repeated down the column in the same dress is read once.
    function wordWidths(column, whole) {
        var widths = new Set([whole]);
        var read = new Set();
        column.forEach(function (cell) {
            var style = getComputedStyle(cell);
            var padding = parseFloat(style.paddingLeft) + parseFloat(style.paddingRight);
            // A transform (a dialog scaling in) scales what a range reads, never offsetWidth.
            var scale = cell.getBoundingClientRect().width / cell.offsetWidth || 1;
            var texts = document.createTreeWalker(cell, NodeFilter.SHOW_TEXT);
            var range = document.createRange();
            while (texts.nextNode()) {
                var dress = texts.currentNode.parentNode.className + " ";
                for (var match of texts.currentNode.data.matchAll(/\S+/g)) {
                    if (read.has(dress + match[0]))
                        continue;
                    read.add(dress + match[0]);
                    range.setStart(texts.currentNode, match.index);
                    range.setEnd(texts.currentNode, match.index + match[0].length);
                    var drawn = Array.prototype.reduce.call(range.getClientRects(), function (sum, line) { return sum + line.width; }, 0);
                    widths.add(Math.min(whole, Math.ceil(drawn / scale + padding)));
                }
            }
        });
        return Array.from(widths);
    }

    // Tightens a table whose width moved without giving anything back: where the row no longer
    // fits, it sheds on and its words are measured again. Answers whether it shed.
    function tighten(root) {
        if (!overflows(root))
            return false;
        releaseWords(root);
        var shed = shedColumns(root);
        fitWords([root]);
        return shed;
    }

    // Runs before the frame's observers are read, so a box moved here leaves none undelivered. A
    // table let go, or fitted for its rows, can draw or drop a scrollbar and move every table under
    // it. That width is this frame's own, so a table that stood fitted takes it as fitted: it sheds
    // on if its row no longer fits and restores nothing. A width that changed before the frame is
    // left for the gauge to report.
    function fitTables() {
        shedFrame = false;
        var queued = Array.from(shedQueued).filter(function (root) { return root.isConnected; });
        shedQueued.clear();
        var settled = Array.from(document.querySelectorAll(".ns-table")).filter(function (root) {
            return shedGauges.has(root) && (queued.indexOf(root) >= 0 || gaugeWidth(root) === shedFitted.get(root));
        });
        var held = releaseHeld();
        queued.forEach(fitColumns);
        fitWords(queued);
        queued.forEach(function (root) {
            tighten(root);
            shedFitted.set(root, gaugeWidth(root));
        });
        // A fit can narrow a table already read, so the round repeats until none sheds or meets a
        // width narrower than every one it was fitted for. Both run out, however a scrollbar comes
        // and goes between two tables: columns to hide, and widths to reach.
        var narrowest = new Map(settled.map(function (root) { return [root, shedFitted.get(root)]; }));
        var fitting = true;
        while (fitting) {
            fitting = false;
            settled.forEach(function (root) {
                var width = gaugeWidth(root);
                var narrower = width < narrowest.get(root);
                var moved = narrower || width !== shedFitted.get(root) || held.indexOf(root) >= 0;
                shedFitted.set(root, width);
                if (narrower)
                    narrowest.set(root, width);
                if (moved && (tighten(root) || narrower))
                    fitting = true;
            });
            held = [];
        }
    }

    function queueFrame() {
        if (shedFrame)
            return;
        shedFrame = true;
        requestAnimationFrame(fitTables);
    }

    function queueFit(root) {
        shedQueued.add(root);
        queueFrame();
    }

    // What a press writes inside a cell, none of it able to move a column: the vendor's ripple
    // (an element appended to the control, re-classed and removed) and the empty anchor a popover
    // such as a row's menu is placed from. A menu's opening otherwise only changes aria-*
    // attributes, which are not watched.
    // A comment draws no box, so it cannot move a column; a text node does and can.
    function shedInert(node) {
        return node.nodeType === Node.COMMENT_NODE
            || (node.nodeType === 1
                && (node.classList.contains("mud-ripple-effect") || node.classList.contains("mud-popover-cascading-value")));
    }

    function shedMoves(record) {
        if (record.type !== "childList")
            return !shedInert(record.target);
        return Array.prototype.some.call(record.addedNodes, function (node) { return !shedInert(node); })
            || Array.prototype.some.call(record.removedNodes, function (node) { return !shedInert(node); });
    }

    // A table is fitted when its own rows or a cell's content change, its editing state, its
    // scroller's width, the window's or a typeface, never for a press or a comment (shedInert) nor a node added elsewhere
    // (a popover, a tooltip): the document is watched only to find the tables that appear after
    // the page loaded.
    //
    // The width is read off a gauge, a box of no height beside the scroller, and fitted inside the
    // ResizeObserver's callback so it lands in the frame that paints that width. Never off the
    // scroller itself: shedding a column re-wraps the rows and so resizes the scroller within its
    // own callback.
    //
    // A box the callback resizes that is no deeper in the page than the gauge cannot be reported in
    // the same frame, and the browser answers with its ResizeObserver loop error, whoever watches
    // that box. A fit that re-wraps the rows changes the table's height, and with it an ancestor's
    // scrollbar and the width of everything beside the table. So the callback fits a table HELD: its
    // outer box is given the height it has (data-ns-held, ns-mud.css) before a column moves, and
    // nothing outside it moves at any point of the fit. The hold precedes the first column because a
    // scrollbar drawn during a fit can stay, where the rows re-wrapped beside it are tall enough to
    // keep it. The next frame lets go before its layout (fitTables), where the move is reported as
    // any other.
    //
    // The width letting go leaves is taken as fitted, never the one a fit guessed: a column the
    // dropped scrollbar's few pixels would free stays hidden until the next width or content
    // change, so a scrollbar that comes and goes cannot swing the table.
    var shedGauges = new WeakMap();
    var shedFitted = new WeakMap();
    var shedHeld = [];

    function gaugeWidth(root) {
        var gauge = shedGauges.get(root);
        return gauge ? gauge.getBoundingClientRect().width : 0;
    }

    // Exact to the fraction, which offsetHeight rounds away and a held box must keep to stay
    // unmoved; under a transform (a dialog scaling in) the rect is not the laid out height.
    function boxHeight(box) {
        var height = box.getBoundingClientRect().height;
        return Math.abs(height - box.offsetHeight) < 1 ? height : box.offsetHeight;
    }

    function releaseHeld() {
        return shedHeld.splice(0).map(function (fit) {
            fit.box.removeAttribute("data-ns-held");
            fit.box.style.removeProperty("--ns-held");
            shedObserver.observe(shedGauges.get(fit.root));
            return fit.root;
        });
    }

    function fitGauges(entries) {
        var fits = [];
        entries.forEach(function (entry) {
            var root = entry.target.parentNode;
            if (!root)
                return;
            var width = gaugeWidth(root);
            if (width === shedFitted.get(root))
                return;
            shedFitted.set(root, width);
            var scroller = root.querySelector(".mud-table-container");
            if (!scroller || !root.querySelector("td"))
                return;
            var box = root.closest(".ns-table-loading-host") || root;
            fits.push({ root: root, box: box, height: boxHeight(box), scrolls: scroller.scrollHeight > scroller.clientHeight });
        });
        if (!fits.length)
            return;
        fits.forEach(function (fit) {
            shedObserver.unobserve(shedGauges.get(fit.root));
            fit.box.style.setProperty("--ns-held", fit.height + "px");
            fit.box.setAttribute("data-ns-held", fit.scrolls ? "scrolls" : "");
            shedHeld.push(fit);
        });
        var roots = fits.map(function (fit) { return fit.root; });
        roots.forEach(fitColumns);
        fitWords(roots);
        roots.forEach(function (root) {
            tighten(root);
            shedFitted.set(root, gaugeWidth(root));
        });
        queueFrame();
    }

    // One observer for every table: tables of one panel move the same scrollbar, so all that changed
    // are held before the first is fitted.
    var shedObserver = typeof ResizeObserver === "function" ? new ResizeObserver(fitGauges) : null;

    function watchTable(root) {
        if (shedWatched.has(root))
            return;
        if (!root.querySelector(".mud-table-container"))
            return;
        shedWatched.add(root);
        if (shedObserver) {
            var gauge = document.createElement("div");
            gauge.className = "ns-table-gauge";
            gauge.setAttribute("aria-hidden", "true");
            gauge.style.cssText = "height:0;flex:none;margin:0;padding:0;border:0";
            root.appendChild(gauge);
            shedGauges.set(root, gauge);
            shedObserver.observe(gauge);
        }
        new MutationObserver(function (records) {
            if (records.some(shedMoves))
                queueFit(root);
        }).observe(root, { childList: true, subtree: true, characterData: true, attributes: true, attributeFilter: ["class"] });
        queueFit(root);
    }

    function findTables(node) {
        if (node.nodeType !== 1)
            return;
        var root = node.closest(".ns-table");
        if (root)
            watchTable(root);
        node.querySelectorAll(".ns-table").forEach(watchTable);
    }

    new MutationObserver(function (records) {
        records.forEach(function (record) {
            record.addedNodes.forEach(findTables);
        });
    }).observe(document.documentElement, { childList: true, subtree: true });
    findTables(document.documentElement);
    function queueTables() {
        document.querySelectorAll(".ns-table").forEach(function (root) {
            watchTable(root);
            queueFit(root);
        });
    }

    window.addEventListener("resize", queueTables);
    // A typeface that arrives after the first draw is as wide as its own letters, not the
    // fallback's the rows were fitted with.
    if (document.fonts && document.fonts.addEventListener)
        document.fonts.addEventListener("loadingdone", queueTables);

    // A text field's camera (NsTextField.Camera): the browser's own BarcodeDetector over the
    // rear camera, with no decoder of the house's behind it, so a browser without one is
    // offered no button at all.
    var scanFormats = ["ean_13", "ean_8", "upc_a", "upc_e", "code_128", "qr_code"];
    // Keyed by the field's own id, never by its video: a stop must reach the camera after the
    // render that removed the video, and a removed element no longer resolves from .NET.
    var scans = new Map();

    // Both the detector and the camera exist only in a secure context, so an http origin that is
    // not localhost answers false here and draws no button, as a browser without the detector
    // does; so does a device whose detector reads none of the formats.
    async function readableFormats() {
        if (!("BarcodeDetector" in window) || !(navigator.mediaDevices && navigator.mediaDevices.getUserMedia))
            return [];
        try {
            var supported = await window.BarcodeDetector.getSupportedFormats();
            return scanFormats.filter(function (format) { return supported.indexOf(format) >= 0; });
        } catch (_) {
            return [];
        }
    }

    async function canScan() {
        return (await readableFormats()).length > 0;
    }

    // Answers null once the camera is drawing into the video, or after a scanStop while it was
    // still opening; otherwise the failure's DOMException name (NotAllowedError for a refusal).
    // The first code read stops the camera before it is handed to the reader's Read, once.
    async function scanStart(id, video, reader) {
        scanStop(id);
        var scan = { stopped: false, stream: null, video: video };
        scans.set(id, scan);

        try {
            var formats = await readableFormats();
            if (formats.length === 0) {
                var gone = scan.stopped;
                scanEnd(id, scan);
                return gone ? null : "NotSupportedError";
            }
            var detector = new window.BarcodeDetector({ formats: formats });
            scan.stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: "environment" }, audio: false });

            if (scan.stopped) {
                stopTracks(scan);
                return null;
            }

            video.srcObject = scan.stream;
            await video.play();
        } catch (failure) {
            var closed = scan.stopped;
            scanEnd(id, scan);
            return closed ? null : (failure && failure.name) || "Error";
        }

        async function tick() {
            if (scan.stopped)
                return;
            try {
                if (video.readyState >= 2) {
                    var codes = await detector.detect(video);
                    var hit = codes.find(function (code) { return code.rawValue; });
                    if (hit && !scan.stopped) {
                        scanEnd(id, scan);
                        // A circuit or page already gone rejects the call, and nobody is left to tell.
                        reader.invokeMethodAsync("Read", hit.rawValue).catch(function () { });
                        return;
                    }
                }
            } catch (_) {
                // A frame the detector cannot read is not the end of the scan.
            }
            if (!scan.stopped)
                setTimeout(tick, 120);
        }

        tick();
        return null;
    }

    function stopTracks(scan) {
        if (scan.stream)
            scan.stream.getTracks().forEach(function (track) { track.stop(); });
    }

    function scanStop(id) {
        var scan = scans.get(id);
        if (scan)
            scanEnd(id, scan);
    }

    // Ends this scan only: after a close and a reopen the id and the video belong to the newer
    // scan, which a late failure of the older one must leave drawing and reading.
    function scanEnd(id, scan) {
        scan.stopped = true;
        stopTracks(scan);
        if (scans.get(id) !== scan)
            return;
        scan.video.srcObject = null;
        scans.delete(id);
    }

    window.nsapp = { appReady, onAppReady, onBootFailed, canBoot, refuseBoot, onBootRefused, scrollToFraction, openTimeline, scrollToId, fractionAt, fractionAcross, fitMark, focusFirst, focusRefused, arrivalFocus, chords, device, recall, remember, download, lightOffer, pressOffer, canScan, scanStart, scanStop, confirmRow, placeOpenRow, lineEntries };
})();