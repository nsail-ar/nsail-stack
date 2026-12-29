// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack
// @vitest-environment happy-dom
/// <reference types="node" />

import { readFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { afterEach, beforeEach, describe, expect, it, type Mock, vi } from "vitest";

// ns.js is the Blazor host's script (NSail.BaseServices.WebApp); this workspace is the Stack's one
// DOM test runner, so its error reporter is proven here by loading the file into a page.
const script = readFileSync(
  resolve(dirname(fileURLToPath(import.meta.url)), "../../../BaseServices/NSail.BaseServices.WebApp/wwwroot/ns.js"),
  "utf8",
);

interface Posted {
  source: string;
  category: string;
  type: string;
  stack: string;
}

const driver = "TypeError: Cannot read properties of null\n"
  + "    at eval (eval at <anonymous> (eval at evaluate (:370:30)), <anonymous>:1:35)";
const extension = "TypeError: x is undefined\n"
  + "    at run (chrome-extension://abcdef/content.js:10:5)\n"
  + "    at moz-extension://1234/inject.js:2:1";
const wrapped = "Error\n"
  + "    at ServiceWorkerContainer.<anonymous> (<anonymous>:573:453)\n"
  + "    at ServiceWorkerContainer.register (<anonymous>:364:195)\n"
  + "    at http://localhost:3000/iam/sign-in:65:45";
const own = "TypeError: the typed text, never sent\n"
  + "    at render (http://localhost:3000/_content/app.js?v=7#top:12:9)\n"
  + "    at chrome-extension://abcdef/content.js:10:5";

let added: [EventTarget, string, EventListenerOrEventListenerObject, any][] = [];
let posts: Posted[][] = [];

function load() {
  const spies = [window, document].map((target) => {
    const add = target.addEventListener.bind(target);

    return vi.spyOn(target, "addEventListener").mockImplementation((type: string, listener: any, options?: any) => {
      added.push([target, type, listener, options]);
      add(type, listener, options);
    });
  });

  new Function(script).call(window);
  spies.forEach((spy) => spy.mockRestore());
}

function thrown(stack: string, type = "TypeError") {
  const error = new Error("the typed text, never sent");

  error.name = type;
  error.stack = stack;
  window.dispatchEvent(new ErrorEvent("error", { error, message: error.message }));
}

function rejected(reason: unknown) {
  const event = new Event("unhandledrejection");

  Object.assign(event, { reason });
  window.dispatchEvent(event);
}

function sent(): Posted[] {
  vi.advanceTimersByTime(60_000);
  return posts.flat();
}

beforeEach(() => {
  vi.useFakeTimers();
  posts = [];
  vi.stubGlobal("fetch", vi.fn((_: string, init: { body: string }) => {
    posts.push(JSON.parse(init.body).errors);
    return Promise.resolve(new Response(null, { status: 204 }));
  }));
  load();
});

afterEach(() => {
  added.forEach(([target, type, listener, options]) => target.removeEventListener(type, listener, options));
  added = [];
  delete (window as any).nsapp;
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

describe("ns.js's error reporter", () => {
  it("posts nothing for an error whose first frame is a driver's or an extension's", () => {
    thrown(driver);
    thrown(extension);
    rejected(Object.assign(new Error("x"), { stack: driver }));
    thrown(wrapped, "Error");
    rejected(Object.assign(new Error("x"), { stack: wrapped }));

    expect(sent()).toEqual([]);
  });

  it("spends none of the page's allowance on a foreign error", () => {
    for (let i = 0; i < 30; i++) {
      thrown(driver);
      thrown(wrapped, "Error");
    }

    for (let i = 0; i < 25; i++) {
      thrown(own);
    }

    const posted = sent();

    expect(posted).toHaveLength(20);
    expect(posted.every((error) => error.stack.includes("http://localhost:3000/_content/app.js"))).toBe(true);
  });

  it("posts an error with one frame of the page's own, type and frames without query or message", () => {
    thrown(own);

    const posted = sent();

    expect(posted).toEqual([{
      source: "Window",
      category: "Script",
      type: "TypeError",
      stack: "    at render (http://localhost:3000/_content/app.js:12:9)\n"
        + "    at chrome-extension://abcdef/content.js:10:5",
    }]);
    expect(JSON.stringify(posted)).not.toContain("typed text");
  });

  // A ResizeObserver loop error's own shape: a file and a message, and no error object.
  it("posts an error that carries a file name and no script error", () => {
    window.dispatchEvent(new ErrorEvent("error", {
      message: "ResizeObserver loop completed with undelivered notifications.",
      filename: "http://localhost:3000/tenants/rings/1",
    }));

    expect(sent()).toEqual([{
      source: "Window",
      category: "Script",
      type: "Error",
      stack: expect.stringContaining("http://localhost:3000/tenants/rings/1"),
    }]);
  });

  it("posts a rejection with no frames at all as UnhandledRejection", () => {
    rejected("a plain string");

    expect(sent()).toEqual([{ source: "Promise", category: "Script", type: "UnhandledRejection", stack: "" }]);
  });
});

describe("ns.js's boot failure", () => {
  const runtime = "    at instantiate (http://localhost:3000/_framework/dotnet.runtime.js:3:100)";

  function compileError() {
    return Object.assign(new WebAssembly.CompileError("WebAssembly.instantiate(): expected magic word"), {
      stack: "CompileError: WebAssembly.instantiate(): expected magic word\n" + runtime,
    });
  }

  function watched() {
    const handler = vi.fn();

    (window as any).nsapp.onBootFailed(handler);
    return handler;
  }

  it("says a module that does not compile once, and the reporter still posts it with its type", () => {
    const handler = watched();

    rejected(compileError());
    rejected(compileError());

    expect(handler).toHaveBeenCalledTimes(1);
    expect(sent()).toEqual([
      { source: "Promise", category: "Script", type: "CompileError", stack: runtime },
      { source: "Promise", category: "Script", type: "CompileError", stack: runtime },
    ]);
  });

  describe("on a framework file that does not download", () => {
    const loader = "    at loadResource (http://localhost:3000/_framework/dotnet.js:4:200)";
    let reload: Mock<() => void>;

    function downloadFailed() {
      rejected(Object.assign(new Error("download 'http://localhost:3000/_framework/dotnet.native.wasm' for dotnet.native.wasm failed 404 Not Found"), {
        stack: "Error: download failed\n" + loader,
      }));
    }

    // The same tab's next document: sessionStorage stays, the page's listeners and state do not.
    function reloaded() {
      added.forEach(([target, type, listener, options]) => target.removeEventListener(type, listener, options));
      added = [];
      delete (window as any).nsapp;
      load();
    }

    beforeEach(() => {
      reload = vi.fn();
      vi.spyOn(window.location, "reload").mockImplementation(reload);
    });

    afterEach(() => {
      vi.unstubAllGlobals();
      sessionStorage.clear();
      vi.restoreAllMocks();
    });

    const fetchLike = "    at Object.U [as fetch_like] (http://localhost:3000/_framework/dotnet.abc123.js:4:6199)";

    function fetchFailed() {
      rejected(Object.assign(new TypeError("Failed to fetch"), { stack: "TypeError: Failed to fetch\n" + fetchLike }));
    }

    const compiling = "    at async http://localhost:3000/_framework/dotnet.o8nw9i3gvk.js:4:28865";

    // The response's body breaks while the browser compiles it: its message names no file.
    function compileBroke(stack = compiling) {
      rejected(Object.assign(new TypeError("network error"), { stack: "TypeError: network error\n" + stack }));
    }

    const cut = "WebAssembly compilation aborted: Network error: Response body loading was aborted";

    // The same break as Chromium throws it when the error carries neither a frame nor a file.
    function compileCut(rows = "") {
      rejected(Object.assign(new TypeError(cut), { stack: `TypeError: ${cut}${rows && "\n" + rows}` }));
    }

    function failedStart() {
      rejected(Object.assign(new Error("Failed to start platform. Reason: TypeError: network error"), {
        stack: "Error: Failed to start platform.\n    at _i (http://localhost:3000/_framework/blazor.web.js:1:207551)",
      }));
    }

    it.each([
      ["the loader's TypeError with a fetch_like frame", fetchFailed],
      ["the loader's TypeError with only an async frame", compileBroke],
      ["the loader's Error that names the file", downloadFailed],
      ["the browser's TypeError that the network cut the compile, with no frame", () => compileCut()],
      ["the browser's TypeError that the network cut the compile, with only its own function's row", () => compileCut(
        "    at WebAssembly.compileStreaming (<anonymous>)")],
      ["a TypeError framed in the loader without a fingerprint", () => compileBroke("    at async http://localhost:3000/_framework/dotnet.js:4:28865")],
      ["a TypeError whose rows name the browser's own functions too", () => compileBroke(
        "    at WebAssembly.compileStreaming (<anonymous>)\n" + compiling + "\n    at async Promise.all (index 0)")],
      ["a TypeError with another engine's rows", () => compileBroke(
        "U@http://localhost:3000/_framework/dotnet.o8nw9i3gvk.js:4:6199\nasync*co@http://localhost:3000/_framework/dotnet.o8nw9i3gvk.js:4:28865")],
    ])("loads the document afresh once and posts nothing for %s, alone", (_, fail) => {
      const handler = watched();

      fail();
      fail();
      failedStart();

      expect(reload).toHaveBeenCalledTimes(1);
      expect(handler).not.toHaveBeenCalled();
      expect(sent()).toEqual([]);
    });

    it.each([
      ["the runtime's file", "    at run (http://localhost:3000/_framework/dotnet.runtime.js:3:100)"],
      ["the runtime's fingerprinted file", "    at run (http://localhost:3000/_framework/dotnet.runtime.o8nw9i3gvk.js:3:100)"],
      ["the native file", "    at run (http://localhost:3000/_framework/dotnet.native.o8nw9i3gvk.js:3:100)"],
      ["the page's own script", "    at run (http://localhost:3000/app.js:1:1)"],
      ["the page's own script above the loader", "    at fetch (http://localhost:3000/app.js:1:1)\n" + compiling],
      ["the page's own script below the loader", compiling + "\n    at run (http://localhost:3000/app.js:1:1)"],
    ])("loads nothing afresh and posts a TypeError with a frame in %s", (_, stack) => {
      const handler = watched();

      compileBroke(stack);

      expect(reload).not.toHaveBeenCalled();
      expect(handler).not.toHaveBeenCalled();
      expect(sent()).toEqual([{ source: "Promise", category: "Script", type: "TypeError", stack }]);
    });

    it("loads nothing afresh and posts a cut compile that the page's own script started", () => {
      const handler = watched();
      const stack = "    at run (http://localhost:3000/app.js:1:1)";

      compileCut(stack);

      expect(reload).not.toHaveBeenCalled();
      expect(handler).not.toHaveBeenCalled();
      expect(sent()).toEqual([{ source: "Promise", category: "Script", type: "TypeError", stack }]);
    });

    it("loads nothing afresh and posts any other TypeError with no frames", () => {
      const handler = watched();

      rejected(Object.assign(new TypeError("Failed to fetch"), { stack: "TypeError: Failed to fetch" }));

      expect(reload).not.toHaveBeenCalled();
      expect(handler).not.toHaveBeenCalled();
      expect(sent()).toEqual([{ source: "Promise", category: "Script", type: "TypeError", stack: "" }]);
    });

    it("posts a TypeError framed in the runtime's file even when a fresh load answers the boot", () => {
      compileBroke(runtime);
      compileBroke();

      expect(reload).toHaveBeenCalledTimes(1);
      expect(sent()).toEqual([{ source: "Promise", category: "Script", type: "TypeError", stack: runtime }]);
    });

    it("loads nothing afresh and posts a loader's TypeError once the app has answered", () => {
      (window as any).nsapp.appReady();
      compileBroke();

      expect(reload).not.toHaveBeenCalled();
      expect(sent()).toEqual([{ source: "Promise", category: "Script", type: "TypeError", stack: compiling }]);
    });

    it("loads the document afresh and posts nothing of the boot it answers", () => {
      const handler = watched();

      fetchFailed();
      fetchFailed();
      fetchFailed();
      downloadFailed();

      const blazor = "    at start (http://localhost:3000/_framework/blazor.web.js:1:900)";

      rejected(Object.assign(new Error("Failed to start platform. Reason: Error: download failed"), {
        stack: "Error: Failed to start platform.\n" + blazor,
      }));

      expect(reload).toHaveBeenCalledTimes(1);
      expect(posts.flat()).toEqual([]);
      expect(handler).not.toHaveBeenCalled();
    });

    it("still posts, before the document leaves, an error that is not the boot's", () => {
      const order: string[] = [];

      reload.mockImplementation(() => order.push("reload"));
      (fetch as any).mockImplementation((_: string, init: { body: string }) => {
        order.push("post");
        posts.push(JSON.parse(init.body).errors);
        return Promise.resolve(new Response(null, { status: 204 }));
      });

      thrown("TypeError: own\n    at run (http://localhost:3000/app.js:1:1)");
      fetchFailed();
      downloadFailed();

      expect(order).toEqual(["post", "reload"]);
      expect(posts.flat().map(e => e.source)).toEqual(["Window"]);
    });

    it("says the failure and stays when the boot after the fresh load fails the same way", () => {
      downloadFailed();
      reloaded();
      posts = [];

      const handler = watched();

      fetchFailed();
      downloadFailed();

      expect(reload).toHaveBeenCalledTimes(1);
      expect(handler).toHaveBeenCalledTimes(1);
      expect(sent()).toEqual([
        { source: "Promise", category: "Script", type: "TypeError", stack: fetchLike },
        { source: "Promise", category: "Script", type: "Error", stack: loader },
      ]);
    });

    it("says the failure and posts every error when the compile breaks again after the fresh load", () => {
      compileBroke();
      reloaded();
      posts = [];

      const handler = watched();

      compileBroke();
      compileBroke();

      expect(reload).toHaveBeenCalledTimes(1);
      expect(handler).toHaveBeenCalledTimes(1);
      expect(sent()).toEqual([
        { source: "Promise", category: "Script", type: "TypeError", stack: compiling },
        { source: "Promise", category: "Script", type: "TypeError", stack: compiling },
      ]);
    });

    it("says the failure and posts every error when the frameless compile is cut again after the fresh load", () => {
      compileCut();
      reloaded();
      posts = [];

      const handler = watched();

      compileCut();
      compileCut();

      expect(reload).toHaveBeenCalledTimes(1);
      expect(handler).toHaveBeenCalledTimes(1);
      expect(sent()).toEqual([
        { source: "Promise", category: "Script", type: "TypeError", stack: "" },
        { source: "Promise", category: "Script", type: "TypeError", stack: "" },
      ]);
    });

    it("loads nothing afresh and posts a cut compile once the app has answered", () => {
      const handler = watched();

      (window as any).nsapp.appReady();
      compileCut();

      expect(reload).not.toHaveBeenCalled();
      expect(handler).not.toHaveBeenCalled();
      expect(sent()).toEqual([{ source: "Promise", category: "Script", type: "TypeError", stack: "" }]);
    });

    it.each(["CompileError", "LinkError", "RuntimeError"] as const)(
      "says and posts a %s whose message says the network cut the compile, with no fresh load", (type) => {
        const handler = watched();

        rejected(Object.assign(new WebAssembly[type](cut), { stack: `${type}: ${cut}` }));

        expect(reload).not.toHaveBeenCalled();
        expect(handler).toHaveBeenCalledTimes(1);
        expect(sent()).toEqual([{ source: "Promise", category: "Script", type, stack: "" }]);
      });

    it("loads afresh again only after a boot has succeeded", () => {
      downloadFailed();
      reloaded();
      (window as any).nsapp.appReady();
      reloaded();

      downloadFailed();

      expect(reload).toHaveBeenCalledTimes(2);
    });

    it("says a WebAssembly error that names a framework file instead of loading afresh", () => {
      const handler = watched();

      rejected(new WebAssembly.CompileError("WebAssembly.instantiateStreaming(): http://localhost:3000/_framework/dotnet.native.wasm"));

      expect(reload).not.toHaveBeenCalled();
      expect(handler).toHaveBeenCalledTimes(1);
    });

    it("says the failure when the tab cannot remember a fresh load", () => {
      vi.stubGlobal("sessionStorage", {
        getItem() {
          throw new Error("denied");
        },
      });
      const handler = watched();

      downloadFailed();

      expect(reload).not.toHaveBeenCalled();
      expect(handler).toHaveBeenCalledTimes(1);
    });
  });

  it("says Blazor's own failed start", () => {
    const handler = watched();

    rejected(new Error("Failed to start platform. Reason: TypeError: x"));

    expect(handler).toHaveBeenCalledTimes(1);
  });

  it("says the runtime's startup assert on a WebAssembly feature, and the reporter still posts it with its type and frames", () => {
    const handler = watched();
    const frames = "    at dt (http://localhost:3000/_framework/dotnet.runtime.js:3:19348)\n"
      + "    at Object.Nc [as configureEmscriptenStartup] (http://localhost:3000/_framework/dotnet.runtime.js:3:181345)";

    rejected(Object.assign(new Error("Assert failed: This browser/engine doesn't support WASM exception handling. Please use a modern version."), {
      stack: "Error: Assert failed: This browser/engine doesn't support WASM exception handling.\n" + frames,
    }));

    expect(handler).toHaveBeenCalledTimes(1);
    expect(sent()).toEqual([{ source: "Promise", category: "Script", type: "Error", stack: frames }]);
  });

  it("answers a handler that arrives after the failure at once", () => {
    rejected(compileError());

    expect(watched()).toHaveBeenCalledTimes(1);
  });

  it("stays quiet for a rejection that is not the boot's", () => {
    const handler = watched();

    rejected(Object.assign(new TypeError("x"), { stack: "TypeError: x\n" + runtime }));
    rejected("a plain string");
    rejected(new Error("Assert failed: Invalid state"));

    expect(handler).not.toHaveBeenCalled();
  });

  it("stays quiet once the app has answered", () => {
    const handler = watched();

    (window as any).nsapp.appReady();
    rejected(compileError());

    expect(handler).not.toHaveBeenCalled();
  });
});
