// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack
// @vitest-environment happy-dom
/// <reference types="node" />

import { readFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// ns.js, NsApp's boot script and NsSplash's refusal handler are the Blazor host's
// (NSail.BaseServices.WebApp, NSail.Components.Mud); this workspace is the Stack's one DOM test
// runner, so whether a browser is handed the runtime is proven here by running the real text.
const stack = resolve(dirname(fileURLToPath(import.meta.url)), "../../..");
const nsJs = readFileSync(resolve(stack, "BaseServices/NSail.BaseServices.WebApp/wwwroot/ns.js"), "utf8");
const host = readFileSync(resolve(stack, "BaseServices/NSail.BaseServices.WebApp/NsApp.razor"), "utf8");
const splash = readFileSync(resolve(stack, "Components/NSail.Components.Mud/NsSplash.razor"), "utf8");

const loaderSrc = "http://localhost:3000/_framework/blazor.web.js";

// The host's inline script, with the loader's address and the culture Razor writes into it.
const boot = [...host.matchAll(/<script>([\s\S]*?)<\/script>/g)].at(-1)![1]
  .replace(/'@Assets\[[^']*'/, `'${loaderSrc}'`)
  .replace(/'@[^']*'/, "'es-AR'");
// The scripts the document itself hands every browser after the head's ns.js, as tags.
const tags = [...host.slice(host.indexOf("<body>")).matchAll(/<script src="@Assets\["([^"]*)"\]"/g)].map((tag) => tag[1]);
const refusal = splash.slice(splash.indexOf("window.nsapp.onBootRefused("), splash.indexOf("window.nsapp.onAppReady("));
const failure = splash.slice(splash.indexOf("window.nsapp.onBootFailed("), splash.lastIndexOf("</script>"));

const notice = "Este navegador no puede abrir la aplicación. Actualizalo o abrila en otro navegador más nuevo.";
const realWasm = WebAssembly;

let added: [EventTarget, string, EventListenerOrEventListenerObject, any][] = [];
let start: ReturnType<typeof vi.fn>;
let posted: string[] = [];

function run(source: string) {
  const spies = [window, document].map((target) => {
    const add = target.addEventListener.bind(target);

    return vi.spyOn(target, "addEventListener").mockImplementation((type: string, listener: any, options?: any) => {
      added.push([target, type, listener, options]);
      add(type, listener, options);
    });
  });

  try {
    new Function(source).call(window);
  } finally {
    spies.forEach((spy) => spy.mockRestore());
  }
}

function nsapp(): any {
  return (window as any).nsapp;
}

function withoutSimd() {
  vi.stubGlobal("WebAssembly", { ...realWasm, validate: () => false, Module: realWasm.Module });
}

function withoutExceptions() {
  vi.stubGlobal("WebAssembly", {
    ...realWasm,
    validate: realWasm.validate,
    Module: function () {
      throw new realWasm.CompileError("invalid opcode");
    },
  });
}

// Blazor's own script reaches the browser as a tag of the document or as one the boot adds. The
// DOM here runs neither, so what the browser does with the one the boot adds is said by `answer`.
function addedLoaders() {
  return [...document.querySelectorAll<HTMLScriptElement>("script[src]")];
}

function answer(type: "load" | "error") {
  addedLoaders().forEach((loader) => loader.dispatchEvent(new Event(type)));
}

// What a browser that cannot parse Blazor's script throws for each one it is handed.
function failToParse() {
  [...tags, ...addedLoaders().map((loader) => loader.src)].forEach(() => {
    const error = new SyntaxError("Unexpected token '{'");

    error.stack = `SyntaxError: Unexpected token '{'\n    at ${loaderSrc}:1:16322`;
    window.dispatchEvent(new ErrorEvent("error", { error, message: error.message }));
  });
}

function rows() {
  return {
    mark: document.getElementById("ns-splash-logo")!,
    name: document.getElementById("ns-splash-name")!,
    track: document.querySelector<HTMLElement>(".ns-splash-track")!,
    loading: document.getElementById("ns-splash-loading")!,
    refused: document.getElementById("ns-splash-refused")!,
    failed: document.getElementById("ns-splash-failed")!,
  };
}

beforeEach(() => {
  vi.useFakeTimers();
  posted = [];
  start = vi.fn();
  vi.stubGlobal("Blazor", { start });
  vi.stubGlobal("fetch", vi.fn((url: string) => {
    posted.push(url);
    return Promise.resolve(new Response(null, { status: 204 }));
  }));
  document.body.innerHTML = `
    <div id="ns-splash"><div id="ns-splash-block">
      <div id="ns-splash-logo"></div>
      <div id="ns-splash-name">Brand</div>
      <div class="ns-splash-track"></div>
      <div id="ns-splash-loading">Cargando</div>
      <div id="ns-splash-refused" role="alert" data-notice="${notice}" hidden></div>
      <div id="ns-splash-failed" role="alert" hidden><button type="button">Recargar</button></div>
    </div></div>`;
});

afterEach(() => {
  added.forEach(([target, type, listener, options]) => target.removeEventListener(type, listener, options));
  added = [];
  delete (window as any).nsapp;
  document.body.innerHTML = "";
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

describe("nsapp.canBoot", () => {
  it("passes an engine with WebAssembly SIMD and final exception handling, so neither probe's bytes refuse every browser", () => {
    run(nsJs);

    expect(nsapp().canBoot()).toBe(true);
  });

  it("refuses an engine whose WebAssembly.validate rejects the SIMD module", () => {
    withoutSimd();
    run(nsJs);

    expect(nsapp().canBoot()).toBe(false);
  });

  it("refuses an engine that cannot compile the exnref module", () => {
    withoutExceptions();
    run(nsJs);

    expect(nsapp().canBoot()).toBe(false);
  });

  it("refuses, without throwing, an engine with no WebAssembly at all", () => {
    vi.stubGlobal("WebAssembly", undefined);
    run(nsJs);

    expect(nsapp().canBoot()).toBe(false);
  });
});

describe("nsapp.refuseBoot", () => {
  it("tells a handler once, whether it was registered before or after the refusal", () => {
    run(nsJs);

    const before = vi.fn();
    const after = vi.fn();

    nsapp().onBootRefused(before);
    nsapp().refuseBoot();
    nsapp().refuseBoot();
    nsapp().onBootRefused(after);

    expect(before).toHaveBeenCalledTimes(1);
    expect(after).toHaveBeenCalledTimes(1);
  });
});

describe("nsapp.onAppReady", () => {
  it("calls no handler that unsubscribed before the app was ready", () => {
    run(nsJs);

    const gone = vi.fn();
    const kept = vi.fn();

    nsapp().onAppReady(gone)();
    nsapp().onAppReady(kept, { once: true });
    nsapp().appReady({ culture: "es-AR" });

    expect(gone).not.toHaveBeenCalled();
    expect(kept).toHaveBeenCalledWith({ culture: "es-AR" });
  });
});

describe("NsApp's boot", () => {
  it("hands a capable browser Blazor's script once, starts it once it has run with the document's culture, and leaves the splash loading", () => {
    run(nsJs);
    run(refusal);
    run(boot);

    expect(tags).toEqual([]);
    expect(addedLoaders().map((loader) => [loader.src, loader.getAttribute("autostart")])).toEqual([[loaderSrc, "false"]]);
    expect(start).not.toHaveBeenCalled();

    answer("load");

    expect(start).toHaveBeenCalledExactlyOnceWith({ webAssembly: { applicationCulture: "es-AR" } });
    expect(rows().refused.hidden).toBe(true);
    expect(rows().loading.style.display).toBe("");
  });

  it("still throws the page's own error where Blazor's script did not download", () => {
    vi.stubGlobal("Blazor", undefined);
    run(nsJs);
    run(boot);

    const loader = addedLoaders()[0];

    expect(() => loader.onerror!(new Event("error"))).toThrow();
  });

  it.each([["SIMD", withoutSimd], ["exception handling", withoutExceptions]])(
    "on a browser without %s hands it no Blazor script, starts nothing, posts nothing and shows the notice in place of the bar and «Cargando»",
    (_, lacking) => {
      lacking();
      run(nsJs);
      run(refusal);
      run(boot);
      failToParse();
      vi.advanceTimersByTime(60_000);

      const { mark, name, track, loading, refused } = rows();

      expect(tags).toEqual([]);
      expect(addedLoaders()).toEqual([]);
      expect(start).not.toHaveBeenCalled();
      expect(posted).toEqual([]);
      expect(track.style.display).toBe("none");
      expect(loading.style.display).toBe("none");
      expect(refused.hidden).toBe(false);
      expect(refused.textContent).toBe(notice);
      expect(mark.style.display).toBe("");
      expect(name.style.display).toBe("");
    },
  );

  // The runtime runs its loader's probes again when it starts, while it compiles
  // dotnet.native.wasm and downloads the assemblies: a browser can answer canBoot yes and the
  // runtime no, and its start then rejects with the startup assert.
  it("on a browser that passes canBoot and fails the runtime's startup assert shows the failure line and «Recargar» in place of the bar and «Cargando»", () => {
    run(nsJs);
    run(refusal);
    run(failure);
    run(boot);
    answer("load");

    const event = new Event("unhandledrejection");

    Object.assign(event, {
      reason: Object.assign(new Error("Assert failed: This browser/engine doesn't support WASM SIMD. Please use a modern version."), {
        stack: "Error: Assert failed\n    at dt (http://localhost:3000/_framework/dotnet.runtime.js:3:19348)",
      }),
    });
    window.dispatchEvent(event);
    vi.advanceTimersByTime(60_000);

    const { mark, name, track, loading, refused, failed } = rows();

    expect(start).toHaveBeenCalledOnce();
    expect(posted).toHaveLength(1);
    expect(track.style.display).toBe("none");
    expect(loading.style.display).toBe("none");
    expect(failed.hidden).toBe(false);
    expect(refused.hidden).toBe(true);
    expect(mark.style.display).toBe("");
    expect(name.style.display).toBe("");
  });

  it("throws nothing and starts nothing where ns.js never defined nsapp", () => {
    expect(() => run(boot)).not.toThrow();
    expect(addedLoaders()).toEqual([]);
    expect(start).not.toHaveBeenCalled();
  });
});
