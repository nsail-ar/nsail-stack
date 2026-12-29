// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack
// @vitest-environment happy-dom
/// <reference types="node" />

import { readFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from "vitest";

// ns.js's column shedding (fitColumns), run from its real text. happy-dom lays nothing out, so a
// header cell is as wide as its data-width and a scroller's row is the sum of the columns it shows;
// every layout read and every shed mark lands in `log`, in order.
const stack = resolve(dirname(fileURLToPath(import.meta.url)), "../../..");
const nsJs = readFileSync(resolve(stack, "BaseServices/NSail.BaseServices.WebApp/wwwroot/ns.js"), "utf8");

type Op = { kind: "read" | "write"; table: Element | null };

let log: Op[] = [];
let frames: FrameRequestCallback[] = [];
let resized: Map<Element, ResizeObserverCallback>;
const widths = new WeakMap<Element, () => number>();
const restore: (() => void)[] = [];

function owner(el: Element) {
  return el.closest(".ns-table");
}

function read(el: Element) {
  log.push({ kind: "read", table: owner(el) });
}

function patch<T extends object>(target: T, name: string, value: (this: any, ...args: any[]) => any) {
  const original = Object.getOwnPropertyDescriptor(target, name);
  Object.defineProperty(target, name, { configurable: true, writable: true, value });
  restore.push(() => {
    if (original)
      Object.defineProperty(target, name, original);
    else
      delete (target as any)[name];
  });
}

// A shed column leaves `leftover` pixels behind, so a batch sized by the widths it read can fall short.
function table(container: number, leftover = 0) {
  const root = document.createElement("div");
  root.className = "ns-table";
  root.innerHTML = `
    <div class="mud-table-container"><table>
      <thead><tr>
        <th data-width="200">Código</th>
        <th class="d-c-sm-table-cell" data-width="100">Rubro</th>
        <th class="d-c-lg-table-cell" data-width="150">Proveedor</th>
        <th class="d-c-md-table-cell" data-width="120">Marca</th>
        <th class="d-c-xl-table-cell" data-width="80">Alta</th>
        <th data-width="40"></th>
      </tr></thead>
      <tbody>${row()}</tbody>
    </table></div>`;
  const scroller = root.querySelector(".mud-table-container")!;
  const head = root.querySelector("thead tr")!;
  let width: number | (() => number) = container;
  const current = () => (typeof width === "function" ? width() : width);

  Object.defineProperty(scroller, "clientWidth", {
    get() {
      read(scroller);
      return current();
    },
  });
  Object.defineProperty(scroller, "scrollWidth", {
    configurable: true,
    get() {
      read(scroller);
      const cells = Array.from(head.children);
      const shown = cells.filter((cell) => !cell.hasAttribute("data-ns-shed"));
      const row = shown.reduce((sum, cell) => sum + Number(cell.getAttribute("data-width")), 0) + leftover * (cells.length - shown.length);
      return Math.max(row, current());
    },
  });

  widths.set(root, current);

  return { root, scroller, resize: (to: number | (() => number)) => (width = to) };
}

function row() {
  return `<tr>
    <td class="ns-col-whole">ARM-TEST-01</td>
    <td class="d-c-sm-table-cell">Tornillos</td>
    <td class="d-c-lg-table-cell">Acme</td>
    <td class="d-c-md-table-cell">Bulonera</td>
    <td class="d-c-xl-table-cell">2026</td>
    <td><button>Editar</button></td>
  </tr>`;
}

function gauge(root: Element) {
  return root.querySelector(":scope > .ns-table-gauge")!;
}

// The browser's one call for every gauge that changed width in a frame.
function report(...roots: Element[]) {
  const entries = roots.map((root) => ({ target: gauge(root) }) as unknown as ResizeObserverEntry);
  resized.get(gauge(roots[0]))!(entries, {} as ResizeObserver);
}

// A panel that draws its scrollbar while its tables are taller than it, in happy-dom's stead: a
// table is as tall as it is held, or as its shown columns make it. Answers the panel's inner
// width, which is every other box's in it.
function panel(bar: (heights: number[]) => boolean, ...grids: ReturnType<typeof table>[]) {
  const height = (root: HTMLElement) =>
    root.hasAttribute("data-ns-held") ? parseFloat(root.style.getPropertyValue("--ns-held")) : shed(root).length ? 400.25 : 600.25;
  const width = () => (bar(grids.map((grid) => height(grid.root))) ? 560 : 575);
  grids.forEach((grid) => {
    grid.resize(width);
    Object.defineProperty(grid.root, "getBoundingClientRect", { configurable: true, value: () => ({ width: width(), height: height(grid.root) }) });
    Object.defineProperty(grid.root, "offsetHeight", { configurable: true, get: () => Math.round(height(grid.root)) });
  });
  return width;
}

function rowElement() {
  const body = document.createElement("tbody");
  body.innerHTML = row();
  return body.firstElementChild!;
}

function shed(root: Element) {
  return Array.from(root.querySelectorAll("thead th"))
    .map((cell, index) => (cell.hasAttribute("data-ns-shed") ? index : -1))
    .filter((index) => index >= 0);
}

async function settle() {
  for (let i = 0; i < 5; i++) {
    await new Promise((done) => setTimeout(done, 0));
    const due = frames;
    frames = [];
    due.forEach((frame) => frame(0));
  }
}

// From the first shed mark on, one letter per operation: a read that follows a write forces the
// browser to lay the page out again.
function sequence(ops: Op[]) {
  return ops
    .slice(ops.findIndex((op) => op.kind === "write"))
    .map((op) => op.kind[0])
    .join("");
}

beforeAll(() => {
  vi.stubGlobal("requestAnimationFrame", (frame: FrameRequestCallback) => {
    frames.push(frame);
    return frames.length;
  });
  resized = new Map();
  vi.stubGlobal(
    "ResizeObserver",
    class {
      constructor(private readonly callback: ResizeObserverCallback) {}
      observe(el: Element) {
        resized.set(el, this.callback);
      }
      unobserve(el: Element) {
        resized.delete(el);
      }
      disconnect() {
        resized.forEach((callback, el) => {
          if (callback === this.callback)
            resized.delete(el);
        });
      }
    },
  );
  vi.stubGlobal("getComputedStyle", (el: Element) => {
    read(el);
    return { display: "table-cell" };
  });
  patch(Element.prototype, "getClientRects", function (this: Element) {
    read(this);
    return [{}];
  });
  // A gauge is as wide as its table's scroller, and reading it is no part of a fit.
  patch(Element.prototype, "getBoundingClientRect", function (this: Element) {
    if (this.classList.contains("ns-table-gauge"))
      return { width: widths.get(this.parentElement!)!() };
    read(this);
    return { width: Number(this.getAttribute("data-width") ?? 0) };
  });
  const setAttribute = Element.prototype.setAttribute;
  const removeAttribute = Element.prototype.removeAttribute;
  patch(Element.prototype, "setAttribute", function (this: Element, name: string, value: string) {
    if (name === "data-ns-shed")
      log.push({ kind: "write", table: owner(this) });
    return setAttribute.call(this, name, value);
  });
  patch(Element.prototype, "removeAttribute", function (this: Element, name: string) {
    if (name === "data-ns-shed")
      log.push({ kind: "write", table: owner(this) });
    return removeAttribute.call(this, name);
  });

  // Once for the file: every run of ns.js watches the document for tables of its own.
  new Function(nsJs).call(window);
});

afterAll(() => {
  restore.reverse().forEach((undo) => undo());
  delete (window as any).nsapp;
  vi.unstubAllGlobals();
});

beforeEach(() => {
  log = [];
  frames = [];
});

afterEach(async () => {
  document.body.innerHTML = "";
  await settle();
});

describe("ns.js's column shedding", () => {
  it("re-fits no table for a node added or removed outside every table", async () => {
    const first = table(400);
    const second = table(400);
    document.body.append(first.root, second.root);
    await settle();
    log = [];

    const ripple = document.createElement("div");
    document.body.append(ripple);
    await settle();
    ripple.remove();
    await settle();

    expect(log).toEqual([]);
    expect(frames).toEqual([]);
  });

  it("re-fits only the table whose rows changed", async () => {
    const first = table(400);
    const second = table(400);
    document.body.append(first.root, second.root);
    await settle();
    log = [];

    const body = first.root.querySelector("tbody")!;
    body.append(rowElement());
    await settle();

    expect(log.some((op) => op.table === first.root)).toBe(true);
    expect(log.some((op) => op.table === second.root)).toBe(false);
    expect(shed(first.root)).toEqual([2, 3, 4]);
    expect(body.lastElementChild!.querySelectorAll("[data-ns-shed]")).toHaveLength(3);
  });

  it("re-fits no table for a control's ripple inside a cell", async () => {
    const grid = table(400);
    document.body.append(grid.root);
    await settle();
    log = [];

    // What MudBlazor 9.10.0's ripple does to the pressed control (MudBlazor.min.js).
    const ripple = document.createElement("span");
    ripple.className = "mud-ripple-effect";
    grid.root.querySelector("tbody button")!.append(ripple);
    ripple.classList.add("mud-ripple-effect-expanding");
    await settle();
    ripple.classList.add("mud-ripple-effect-fading");
    await settle();
    ripple.remove();
    await settle();

    expect(log).toEqual([]);
    expect(frames).toEqual([]);
    expect(shed(grid.root)).toEqual([2, 3, 4]);
  });

  it("re-fits no table for a row's menu opening from its cell", async () => {
    const grid = table(400);
    // The closed «Más acciones» as MudBlazor 9.10.0 renders it in the cell (NsMenu over MudMenu).
    grid.root.querySelector("tbody td:last-child")!.innerHTML = `
      <span class="ns-action-toolbar"><span class="ns-menu-keys"><div id="mudinputqrutwppf" class="mud-menu ns-menu">
        <button aria-haspopup="menu" aria-expanded="false" aria-label="Más acciones" type="button"
                class="mud-button-root mud-icon-button mud-inherit-text hover:mud-inherit-hover mud-ripple mud-ripple-icon mud-menu-icon-button-activator">
          <span class="mud-icon-button-label"><svg class="mud-icon-root mud-svg-icon mud-icon-size-medium"></svg></span>
        </button>
        <div id="popover-07b18382-008a-4f1b-8398-207c83cb51ab" class="mud-popover-cascading-value"></div>
      </div></span></span>`;
    document.body.append(grid.root);
    await settle();
    log = [];

    // Opening: the press's ripple, then the activator's state; the list itself draws in the
    // popover provider, outside every table. Should the vendor redraw the anchor, that too.
    const activator = grid.root.querySelector(".mud-menu button")!;
    const ripple = document.createElement("span");
    ripple.className = "mud-ripple-effect";
    activator.append(ripple);
    ripple.classList.add("mud-ripple-effect-expanding");
    activator.setAttribute("aria-expanded", "true");
    activator.setAttribute("aria-controls", "menu-lista57rf3hy");
    const anchor = grid.root.querySelector(".mud-popover-cascading-value")!;
    anchor.replaceWith(anchor.cloneNode());
    await settle();
    ripple.classList.add("mud-ripple-effect-fading");
    ripple.remove();
    await settle();

    expect(log).toEqual([]);
    expect(frames).toEqual([]);
    expect(shed(grid.root)).toEqual([2, 3, 4]);
  });

  it("re-fits no table for a comment Blazor adds to a row's menu and removes", async () => {
    const grid = table(400);
    grid.root.querySelector("tbody td:last-child")!.innerHTML = `<div class="mud-menu ns-menu"><button type="button"></button></div>`;
    document.body.append(grid.root);
    await settle();
    log = [];

    const marker = document.createComment("!");
    grid.root.querySelector(".mud-menu")!.append(marker);
    await settle();
    marker.remove();
    await settle();

    expect(log).toEqual([]);
    expect(frames).toEqual([]);
    expect(shed(grid.root)).toEqual([2, 3, 4]);
  });

  it("re-fits a table whose cell gained or lost a text node", async () => {
    const grid = table(400);
    document.body.append(grid.root);
    await settle();
    log = [];

    const text = document.createTextNode("ARM-TEST-01-LARGO");
    grid.root.querySelector("tbody td")!.append(text);
    await new Promise((done) => setTimeout(done, 0));
    expect(frames).toHaveLength(1);
    await settle();

    text.remove();
    await new Promise((done) => setTimeout(done, 0));
    expect(frames).toHaveLength(1);
  });

  // Blazor writes a changed value into the text node already there.
  it("re-fits a table whose cell's text was rewritten in place", async () => {
    const grid = table(400);
    document.body.append(grid.root);
    await settle();

    grid.root.querySelector("tbody td")!.firstChild!.nodeValue = "ARM-TEST-01-LARGO";
    await new Promise((done) => setTimeout(done, 0));

    expect(frames).toHaveLength(1);
  });

  it("re-fits a table for one record that adds a comment with an element", async () => {
    const grid = table(400);
    document.body.append(grid.root);
    await settle();
    log = [];

    const nodes = document.createDocumentFragment();
    nodes.append(document.createComment("!"), rowElement());
    grid.root.querySelector("tbody")!.append(nodes);
    await new Promise((done) => setTimeout(done, 0));

    expect(frames).toHaveLength(1);
    await settle();
    expect(log.some((op) => op.kind === "write" && op.table === grid.root)).toBe(true);
  });

  it("re-fits a table whose cell's own content changed", async () => {
    const grid = table(400);
    document.body.append(grid.root);
    await settle();
    log = [];

    const word = document.createElement("strong");
    word.textContent = "ARM-TEST-01-LARGO";
    grid.root.querySelector("tbody td")!.append(word);
    await new Promise((done) => setTimeout(done, 0));

    expect(frames).toHaveLength(1);
    await settle();
    expect(log.some((op) => op.kind === "read" && op.table === grid.root)).toBe(true);
  });

  it("re-fits only the table whose scroller resized", async () => {
    const first = table(400);
    const second = table(400);
    document.body.append(first.root, second.root);
    await settle();
    log = [];

    first.resize(700);
    report(first.root);

    expect(shed(first.root)).toEqual([]);
    expect(log.some((op) => op.table === second.root)).toBe(false);
  });

  // A shed re-wraps the rows, so it resizes the scroller and the table inside it: the box watched
  // is a root's child of no height that holds neither, which a shed moves only through an
  // ancestor's scrollbar.
  it("watches a gauge beside the scroller, never the scroller it sheds inside", async () => {
    const grid = table(400);
    document.body.append(grid.root);
    await settle();

    const watched = Array.from(resized.keys()).filter((el) => owner(el) === grid.root);
    expect(watched).toEqual([gauge(grid.root)]);
    expect(watched[0].parentElement).toBe(grid.root);
    expect(watched[0].contains(grid.scroller)).toBe(false);
    expect((watched[0] as HTMLElement).style.height).toBe("0px");
  });

  it("fits nothing for a width it last fitted", async () => {
    const grid = table(400);
    document.body.append(grid.root);
    await settle();
    grid.resize(390);
    report(grid.root);
    await settle();
    log = [];

    report(grid.root);

    expect(log.some((op) => op.kind === "write")).toBe(false);
    expect(shed(grid.root)).toEqual([2, 3, 4]);
  });

  // A box resized inside its own callback and still observed raises the browser's loop error.
  it("lets go of a gauge its fit moved, and watches it again from the next frame without fitting twice", async () => {
    const grid = table(800);
    document.body.append(grid.root);
    await settle();
    const width = () => (shed(grid.root).length ? 575 : 560);
    grid.resize(width);

    report(grid.root);
    expect(shed(grid.root)).toEqual([2, 4]);
    expect(resized.has(gauge(grid.root))).toBe(false);

    log = [];
    await settle();
    expect(resized.has(gauge(grid.root))).toBe(true);
    report(grid.root);
    expect(log.some((op) => op.kind === "write")).toBe(false);
    expect(shed(grid.root)).toEqual([2, 4]);
  });

  it("fits to the width a scrollbar drawn by its own shed leaves, within the same fit", async () => {
    const grid = table(800);
    document.body.append(grid.root);
    await settle();
    let scrollbar = false;
    const width = () => {
      scrollbar ||= shed(grid.root).length > 0;
      return scrollbar ? 450 : 560;
    };
    grid.resize(width);

    report(grid.root);

    expect(shed(grid.root)).toEqual([2, 3, 4]);
    expect(grid.scroller.scrollWidth).toBeLessThanOrEqual(grid.scroller.clientWidth);
  });

  // The browser raises its loop error for any watched box a callback resizes no deeper than the
  // gauge: a tab strip above the table is as wide as the panel its scrollbar leaves.
  it("moves no other box of the page in the frame it fits, and reports the move in the next", async () => {
    const grid = table(800);
    document.body.append(grid.root);
    await settle();
    const strip = panel(([height]) => height > 500, grid);
    expect(strip()).toBe(560);

    report(grid.root);

    expect(shed(grid.root)).toEqual([2, 4]);
    expect(strip()).toBe(560);

    log = [];
    await settle();
    expect(grid.root.hasAttribute("data-ns-held")).toBe(false);
    expect(strip()).toBe(575);
    report(grid.root);
    expect(log.some((op) => op.kind === "write")).toBe(false);
    expect(strip()).toBe(575);
  });

  it("holds every table a frame fits, so no fit moves the panel they share until the next frame", async () => {
    const first = table(800);
    const second = table(800);
    document.body.append(first.root, second.root);
    await settle();
    const strip = panel((heights) => heights.some((height) => height > 500), first, second);

    report(first.root, second.root);

    expect([shed(first.root), shed(second.root)]).toEqual([[2, 4], [2, 4]]);
    expect(strip()).toBe(560);
    await settle();
    expect(strip()).toBe(575);
  });

  // Rows can wrap taller beside a scrollbar than without it, and so keep one drawn that would not
  // be drawn anew: the same columns stand at either width, by what was there before.
  it("takes the width letting go leaves as fitted, though a fit beside a scrollbar would keep it", async () => {
    const grid = table(570);
    document.body.append(grid.root);
    await settle();
    let bar = false;
    grid.resize(() => {
      if (grid.root.hasAttribute("data-ns-held"))
        bar = false;
      else if (!shed(grid.root).length)
        bar = true;
      return bar ? 560 : 575;
    });

    report(grid.root);
    expect(shed(grid.root)).toEqual([2, 4]);
    await settle();

    log = [];
    for (let frame = 0; frame < 3; frame++) {
      report(grid.root);
      await settle();
    }
    expect(log.some((op) => op.kind === "write")).toBe(false);
    expect(shed(grid.root)).toEqual([2, 4]);
  });

  it("holds a table before a column of it moves", async () => {
    const grid = table(400);
    document.body.append(grid.root);
    await settle();
    grid.resize(560);
    const held: boolean[] = [];
    const attribute = Element.prototype.removeAttribute;
    grid.root.querySelectorAll("th").forEach((cell) => {
      cell.removeAttribute = function (name: string) {
        held.push(grid.root.hasAttribute("data-ns-held"));
        attribute.call(this, name);
      };
    });

    report(grid.root);

    expect(shed(grid.root)).toEqual([2, 4]);
    expect(held.length).toBeGreaterThan(0);
    expect(held).not.toContain(false);
  });

  it("sheds on, once, when letting go draws a scrollbar the row no longer fits beside", async () => {
    const grid = table(560);
    document.body.append(grid.root);
    await settle();
    grid.resize(() => (grid.root.hasAttribute("data-ns-held") || shed(grid.root).length ? 700 : 685));

    report(grid.root);
    expect(shed(grid.root)).toEqual([]);

    await settle();
    expect(shed(grid.root)).toEqual([4]);

    log = [];
    report(grid.root);
    await settle();
    expect(log.some((op) => op.kind === "write")).toBe(false);
  });

  it("fits a width that changed while the table was held", async () => {
    const grid = table(400);
    document.body.append(grid.root);
    await settle();

    grid.resize(560);
    report(grid.root);
    grid.resize(700);
    await settle();
    report(grid.root);

    expect(shed(grid.root)).toEqual([]);
  });

  it("leaves a container that already scrolls its own scrollbar while its table is held", async () => {
    const grid = table(400);
    document.body.append(grid.root);
    await settle();
    Object.defineProperty(grid.scroller, "scrollHeight", { configurable: true, get: () => 900 });
    Object.defineProperty(grid.scroller, "clientHeight", { configurable: true, get: () => 300 });
    grid.resize(560);

    report(grid.root);

    expect(grid.root.getAttribute("data-ns-held")).toBe("scrolls");
  });

  it("lets go of a held table before fitting it for rows that changed", async () => {
    const grid = table(800);
    document.body.append(grid.root);
    await settle();
    panel(([height]) => height > 500, grid);
    report(grid.root);
    expect(grid.root.hasAttribute("data-ns-held")).toBe(true);

    // The row's own fit is queued ahead of the frame that would let go.
    const held: boolean[] = [];
    const scroller = Object.getOwnPropertyDescriptor(grid.scroller, "scrollWidth")!;
    Object.defineProperty(grid.scroller, "scrollWidth", {
      configurable: true,
      get() {
        held.push(grid.root.hasAttribute("data-ns-held"));
        return scroller.get!.call(this);
      },
    });
    grid.root.querySelector("tbody")!.append(rowElement());
    await new Promise((done) => setTimeout(done, 0));
    frames.reverse();
    await settle();

    expect(held.length).toBeGreaterThan(0);
    expect(held).not.toContain(true);
  });

  it("reads every width before it marks a column, and lays out once after the batch", async () => {
    const fresh = table(400);
    document.body.append(fresh.root);
    await settle();

    expect(shed(fresh.root)).toEqual([2, 3, 4]);
    expect(sequence(log)).toMatch(/^w+r+$/);
  });

  it("sheds another batch only while the row still overflows after the first", async () => {
    const short = table(400, 30);
    document.body.append(short.root);
    await settle();

    expect(shed(short.root)).toEqual([1, 2, 3, 4]);
    // The reads at the end are the words' (breakWords), of a row that nothing makes fit.
    expect(sequence(log)).toMatch(/^w+r+w+r+$/);
  });

  it("sheds the widest Breakpoint first and stops once the row fits", async () => {
    const narrow = table(560);
    document.body.append(narrow.root);
    await settle();

    expect(shed(narrow.root)).toEqual([2, 4]);
  });

  it("frees every column while a row is open for editing, and sheds again once it closes", async () => {
    const grid = table(400);
    document.body.append(grid.root);
    await settle();

    grid.root.classList.add("ns-table-editing");
    await settle();
    expect(shed(grid.root)).toEqual([]);

    grid.root.classList.remove("ns-table-editing");
    await settle();
    expect(shed(grid.root)).toEqual([2, 3, 4]);
  });

  it("fits a table that appears after the page loaded, inside one already drawn", async () => {
    const dialog = document.createElement("div");
    document.body.append(dialog);
    await settle();

    const late = table(400);
    dialog.append(late.root);
    await settle();

    expect(shed(late.root)).toEqual([2, 3, 4]);
  });

  it("re-fits on a window resize", async () => {
    const wide = table(400);
    document.body.append(wide.root);
    await settle();

    wide.resize(800);
    window.dispatchEvent(new Event("resize"));
    await settle();

    expect(shed(wide.root)).toEqual([]);
  });
});
