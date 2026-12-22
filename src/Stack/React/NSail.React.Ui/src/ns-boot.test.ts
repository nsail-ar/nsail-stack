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

// The host's inline script, with the culture Razor writes into it.
const boot = [...host.matchAll(/<script>([\s\S]*?)<\/script>/g)].at(-1)![1].replace(/'@[^']*'/, "'es-AR'");
const refusal = splash.slice(splash.indexOf("window.nsapp.onBootRefused("), splash.indexOf("window.nsapp.onAppReady("));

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

function rows() {
  return {
    mark: document.getElementById("ns-splash-logo")!,
    name: document.getElementById("ns-splash-name")!,
    track: document.querySelector<HTMLElement>(".ns-splash-track")!,
    loading: document.getElementById("ns-splash-loading")!,
    refused: document.getElementById("ns-splash-refused")!,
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
      <div id="ns-splash-refused" role="alert" data-notice="${notice}" style="display:none"></div>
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

describe("NsApp's boot", () => {
  it("starts Blazor with the document's culture on a capable browser and leaves the splash loading", () => {
    run(nsJs);
    run(refusal);
    run(boot);

    expect(start).toHaveBeenCalledExactlyOnceWith({ webAssembly: { applicationCulture: "es-AR" } });
    expect(rows().refused.style.display).toBe("none");
    expect(rows().loading.style.display).toBe("");
  });

  it.each([["SIMD", withoutSimd], ["exception handling", withoutExceptions]])(
    "on a browser without %s starts nothing, posts nothing and shows the notice in place of the bar and «Cargando»",
    (_, lacking) => {
      lacking();
      run(nsJs);
      run(refusal);
      run(boot);
      vi.advanceTimersByTime(60_000);

      const { mark, name, track, loading, refused } = rows();

      expect(start).not.toHaveBeenCalled();
      expect(posted).toEqual([]);
      expect(track.style.display).toBe("none");
      expect(loading.style.display).toBe("none");
      expect(refused.style.display).toBe("");
      expect(refused.textContent).toBe(notice);
      expect(mark.style.display).toBe("");
      expect(name.style.display).toBe("");
    },
  );

  it("throws nothing and starts nothing where ns.js never defined nsapp", () => {
    expect(() => run(boot)).not.toThrow();
    expect(start).not.toHaveBeenCalled();
  });
});
