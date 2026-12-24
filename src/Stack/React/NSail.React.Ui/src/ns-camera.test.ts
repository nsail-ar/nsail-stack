// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack
// @vitest-environment happy-dom
/// <reference types="node" />

import { readFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// ns.js's field camera (nsapp.scanStart, NsCamera), run from its real text over a stubbed
// BarcodeDetector and getUserMedia whose answers each test holds until it lets them go.
const stack = resolve(dirname(fileURLToPath(import.meta.url)), "../../..");
const nsJs = readFileSync(resolve(stack, "BaseServices/NSail.BaseServices.WebApp/wwwroot/ns.js"), "utf8");

type Held<T> = { promise: Promise<T>; resolve: (value: T) => void; reject: (failure: unknown) => void };

function held<T>(): Held<T> {
  let resolve!: (value: T) => void;
  let reject!: (failure: unknown) => void;
  const promise = new Promise<T>((yes, no) => {
    resolve = yes;
    reject = no;
  });
  return { promise, resolve, reject };
}

function stream() {
  const track = { stop: vi.fn() };
  return { track, getTracks: () => [track] };
}

function video(play: () => Promise<void> = () => Promise.resolve()) {
  return { srcObject: null as unknown, readyState: 4, play: vi.fn(play) };
}

function reader() {
  return { invokeMethodAsync: vi.fn(() => Promise.resolve()) };
}

function failure(name: string) {
  return new DOMException("", name);
}

let formats: (() => Promise<string[]>)[] = [];
let cameras: (() => Promise<unknown>)[] = [];
let codes: { rawValue: string }[] = [];

function nsapp(): any {
  return (window as any).nsapp;
}

async function settle() {
  await vi.advanceTimersByTimeAsync(0);
}

beforeEach(() => {
  vi.useFakeTimers();
  formats = [];
  cameras = [];
  codes = [];
  const detector = class {
    static getSupportedFormats() {
      return (formats.shift() ?? (() => Promise.resolve(["ean_13", "qr_code"])))();
    }
    detect() {
      return Promise.resolve(codes);
    }
  };
  vi.stubGlobal("BarcodeDetector", detector);
  (window as any).BarcodeDetector = detector;
  Object.defineProperty(navigator, "mediaDevices", {
    configurable: true,
    value: { getUserMedia: () => cameras.shift()!() },
  });
  new Function(nsJs).call(window);
});

afterEach(() => {
  delete (window as any).nsapp;
  delete (window as any).BarcodeDetector;
  delete (navigator as any).mediaDevices;
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

describe("nsapp.scanStart", () => {
  it("lets a failure of a scan closed while play() was pending end only that scan", async () => {
    const playing = held<void>();
    const first = stream();
    const second = stream();
    const box = video();
    box.play.mockImplementationOnce(() => playing.promise);
    cameras.push(() => Promise.resolve(first), () => Promise.resolve(second));
    const read = reader();

    const opening = nsapp().scanStart("code", box, read);
    await settle();
    nsapp().scanStop("code");
    expect(await nsapp().scanStart("code", box, read)).toBeNull();

    playing.reject(failure("AbortError"));
    expect(await opening).toBeNull();

    expect(second.track.stop).not.toHaveBeenCalled();
    expect(box.srcObject).toBe(second);

    codes = [{ rawValue: "7790001000012" }];
    await vi.advanceTimersByTimeAsync(120);
    expect(read.invokeMethodAsync).toHaveBeenCalledTimes(1);
    expect(read.invokeMethodAsync).toHaveBeenCalledWith("Read", "7790001000012");
  });

  it("lets a failure of a scan closed while its permission prompt was pending end only that scan", async () => {
    const prompt = held<unknown>();
    const second = stream();
    const box = video();
    cameras.push(() => prompt.promise, () => Promise.resolve(second));

    const opening = nsapp().scanStart("code", box, reader());
    await settle();
    nsapp().scanStop("code");
    expect(await nsapp().scanStart("code", box, reader())).toBeNull();

    prompt.reject(failure("AbortError"));
    expect(await opening).toBeNull();

    expect(second.track.stop).not.toHaveBeenCalled();
    expect(box.srcObject).toBe(second);
  });

  it("stops the stream a prompt answers after its scan was closed, and only that one", async () => {
    const prompt = held<unknown>();
    const late = stream();
    const second = stream();
    const box = video();
    cameras.push(() => prompt.promise, () => Promise.resolve(second));

    const opening = nsapp().scanStart("code", box, reader());
    await settle();
    nsapp().scanStop("code");
    await nsapp().scanStart("code", box, reader());

    prompt.resolve(late);
    expect(await opening).toBeNull();

    expect(late.track.stop).toHaveBeenCalled();
    expect(second.track.stop).not.toHaveBeenCalled();
    expect(box.srcObject).toBe(second);
  });

  it("leaves a newer scan alone when a closed one finds no format to read", async () => {
    const supported = held<string[]>();
    const second = stream();
    const box = video();
    formats.push(() => supported.promise);
    cameras.push(() => Promise.resolve(second));

    const opening = nsapp().scanStart("code", box, reader());
    await settle();
    nsapp().scanStop("code");
    expect(await nsapp().scanStart("code", box, reader())).toBeNull();

    supported.resolve([]);
    expect(await opening).toBeNull();

    expect(second.track.stop).not.toHaveBeenCalled();
    expect(box.srcObject).toBe(second);
  });

  it("answers NotSupportedError where the detector reads none of the formats", async () => {
    formats.push(() => Promise.resolve(["aztec"]));

    expect(await nsapp().scanStart("code", video(), reader())).toBe("NotSupportedError");
  });

  it("closes once on the first code read and hands it to the reader once", async () => {
    const camera = stream();
    const box = video();
    const read = reader();
    cameras.push(() => Promise.resolve(camera));
    codes = [{ rawValue: "7790001000012" }];

    expect(await nsapp().scanStart("code", box, read)).toBeNull();
    await vi.advanceTimersByTimeAsync(500);

    expect(read.invokeMethodAsync).toHaveBeenCalledTimes(1);
    expect(camera.track.stop).toHaveBeenCalled();
    expect(box.srcObject).toBeNull();
  });

  it("catches a Read the circuit can no longer answer", async () => {
    const unhandled = vi.fn();
    process.on("unhandledRejection", unhandled);
    try {
      cameras.push(() => Promise.resolve(stream()));
      codes = [{ rawValue: "7790001000012" }];
      // A plain function: a vi.fn() handles the promise it returns, so no rejection would go unhandled.
      let calls = 0;
      const read = {
        invokeMethodAsync: () => {
          calls++;
          return Promise.reject(new Error("JavaScript interop calls cannot be issued at this time."));
        },
      };

      await nsapp().scanStart("code", video(), read);
      await vi.advanceTimersByTimeAsync(0);
      vi.useRealTimers();
      await new Promise((done) => setTimeout(done, 10));

      expect(calls).toBe(1);
      expect(unhandled).not.toHaveBeenCalled();
    } finally {
      process.off("unhandledRejection", unhandled);
    }
  });

  it("answers a refusal with NotAllowedError", async () => {
    const box = video();
    cameras.push(() => Promise.reject(failure("NotAllowedError")));

    expect(await nsapp().scanStart("code", box, reader())).toBe("NotAllowedError");
    expect(box.srcObject).toBeNull();
  });

  it("answers no failure for a scan closed while the camera opened", async () => {
    const prompt = held<unknown>();
    cameras.push(() => prompt.promise);

    const opening = nsapp().scanStart("code", video(), reader());
    await settle();
    nsapp().scanStop("code");
    prompt.reject(failure("AbortError"));

    expect(await opening).toBeNull();
  });
});
