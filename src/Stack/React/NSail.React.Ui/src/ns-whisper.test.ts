// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack
// @vitest-environment happy-dom
/// <reference types="node" />

import { readFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// ns.js is the Blazor host's script (NSail.BaseServices.WebApp); this workspace is the Stack's one
// DOM test runner, so which control the whisper picks is proven here by loading the file into a page.
const script = readFileSync(
  resolve(dirname(fileURLToPath(import.meta.url)), "../../../BaseServices/NSail.BaseServices.WebApp/wwwroot/ns.js"),
  "utf8",
);

const dwell = 2500;

let added: [EventTarget, string, EventListenerOrEventListenerObject, any][] = [];
let thrown: unknown[] = [];

// The page's listeners, each watched for what it throws: the DOM here may report a listener's
// error or swallow it, and the reporter drops one whose first frame names no URL.
function load() {
  const spies = [window, document].map((target) => {
    const add = target.addEventListener.bind(target);

    return vi.spyOn(target, "addEventListener").mockImplementation((type: string, listener: any, options?: any) => {
      const watched = (e: Event) => {
        try {
          listener(e);
        } catch (error) {
          thrown.push(error);
        }
      };

      added.push([target, type, watched, options]);
      add(type, watched, options);
    });
  });

  new Function(script).call(window);
  spies.forEach((spy) => spy.mockRestore());
}

// An engine that cannot say these pseudo-classes: it rejects the whole selector list that holds
// one, and answers CSS.supports with no.
function engineWithout(...pseudos: string[]) {
  const rejects = (selector: string) => pseudos.some((pseudo) => selector.includes(pseudo));

  for (const method of ["matches", "closest", "querySelector", "querySelectorAll"] as const) {
    const real = Element.prototype[method] as (selector: string) => any;

    vi.spyOn(Element.prototype, method).mockImplementation(function (this: Element, selector: string) {
      if (rejects(selector))
        throw new DOMException(`'${selector}' is not a valid selector.`, "SyntaxError");

      return real.call(this, selector);
    } as any);
  }

  vi.stubGlobal("CSS", { supports: (condition: string) => !rejects(condition) });
}

function enter(el: Element, pointerType = "mouse") {
  el.dispatchEvent(Object.assign(new Event("pointerenter"), { pointerType }));
}

function whispered() {
  vi.advanceTimersByTime(dwell);

  return document.querySelector(".ns-whisper-open")?.textContent ?? null;
}

// The DOM here lays nothing out: a label's cut is said by its two widths.
function cut(label: Element) {
  Object.defineProperty(label, "scrollWidth", { value: 200 });
  Object.defineProperty(label, "clientWidth", { value: 80 });
}

function byId(id: string) {
  return document.getElementById(id)!;
}

beforeEach(() => {
  vi.useFakeTimers();
  thrown = [];
  document.body.innerHTML = `
    <div id="ns-splash-refused" role="alert" tabindex="0">Este navegador no puede abrir la aplicación.</div>
    <button id="boxed" class="mud-button-root"><span class="mud-button-label"><span id="word" class="ns-button-label">Presupuestar y enviar</span></span></button>
    <button id="bare" class="mud-button-root"><span class="mud-button-label">Presupuestar</span></button>
    <button id="named" class="mud-button-root" data-ns-whisper="Guardar"><svg></svg></button>
    <span id="host" data-ns-whisper="Por qué"><button id="inner" class="mud-button-root"><span class="mud-button-label"><span id="innerWord" class="ns-button-label">Enviar todo</span></span></button></span>
    <button id="outer" class="mud-button-root"><span class="mud-button-label"><span class="ns-button-label">Afuera</span></span><i id="mark" data-ns-whisper="Adentro"></i></button>
    <a id="chip" data-ns-whisper="Vence mañana" data-ns-whisper-tap>3</a>`;
  ["word", "innerWord"].forEach((id) => cut(byId(id)));
});

afterEach(() => {
  added.forEach(([target, type, listener, options]) => target.removeEventListener(type, listener, options));
  added = [];
  delete (window as any).nsapp;
  document.body.innerHTML = "";
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

describe("the whisper on an engine without :has()", () => {
  it.each([[[":has("]], [[":has(", ":focus-visible"]]])("throws nothing as the pointer enters or focus lands, without %s", (pseudos) => {
    engineWithout(...pseudos);
    load();

    for (const id of ["ns-splash-refused", "word", "bare", "named"]) {
      enter(byId(id));
      byId(id).dispatchEvent(new Event("focusin", { bubbles: true }));
    }

    expect(thrown).toEqual([]);
  });

  it("throws nothing on a chip's tap, which opens its sentence", () => {
    engineWithout(":has(");
    load();
    byId("chip").dispatchEvent(Object.assign(new Event("pointerdown", { bubbles: true }), { pointerType: "touch" }));
    byId("chip").dispatchEvent(Object.assign(new Event("click", { bubbles: true, cancelable: true }), { pointerType: "touch" }));

    expect(thrown).toEqual([]);
    expect(document.querySelector(".ns-whisper-open")?.textContent).toBe("Vence mañana");
  });
});

describe("the control the whisper picks", () => {
  it.each([
    ["a boxed face with a cut label and no declared word", "word", "Presupuestar y enviar"],
    ["a control that declares its word", "named", "Guardar"],
    ["the boxed face inside a declared trigger", "innerWord", "Enviar todo"],
    ["the declared trigger inside a boxed face", "mark", "Adentro"],
    ["a boxed face with no label span: none", "bare", null],
  ])("%s", (_, id, text) => {
    load();
    enter(byId(id));

    expect(whispered()).toBe(text);
  });

  it("answers a keyboard's focus on an engine that says :focus-visible", () => {
    const real = Element.prototype.matches;

    vi.spyOn(Element.prototype, "matches").mockImplementation(function (this: Element, selector: string) {
      return selector === ":focus-visible" || real.call(this, selector);
    });
    vi.stubGlobal("CSS", { supports: () => true });
    load();
    byId("named").dispatchEvent(new Event("focusin", { bubbles: true }));

    expect(whispered()).toBe("Guardar");
  });
});
