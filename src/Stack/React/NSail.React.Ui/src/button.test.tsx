// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack
// @vitest-environment happy-dom

import { act } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { BusinessError } from "@nsail/stack";
import { NsButton } from "./button";
import { clear, draw } from "./app.test-support";

afterEach(clear);

const catalog = { "Shop.Pay": "Pagar" };

describe("NsButton", () => {
  it("names its act from the catalog", async () => {
    const { host } = await draw(<NsButton text="Shop.Pay" />, { catalog });

    expect(host.querySelector("button")!.textContent).toBe("Pagar");
  });

  // ui/actions.md: an act in flight keeps its word beside the progress glyph.
  it("keeps its word beside the progress while busy, and refuses a second press", async () => {
    const { host } = await draw(<NsButton text="Shop.Pay" variant="primary" busy />, { catalog });
    const button = host.querySelector("button")!;

    expect(button.textContent).toContain("Pagar");
    expect(button.querySelector("[role=progressbar]")).not.toBeNull();
    expect(button.className).toContain("MuiButton-loadingPositionStart");
    expect(button.disabled).toBe(true);
    expect(button.getAttribute("aria-busy")).toBe("true");
  });

  it.each(["default", "primary", "danger", "quiet"] as const)("draws its icon before its word (%s)", async (variant) => {
    const { host } = await draw(<NsButton text="Shop.Pay" variant={variant} icon={<svg data-mark="" />} />, { catalog });
    const button = host.querySelector("button")!;
    const mark = button.querySelector("[data-mark]")!;
    const word = [...button.childNodes].find((node) => node.textContent === "Pagar")!;

    expect(button.textContent).toBe("Pagar");
    expect(mark.compareDocumentPosition(word) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it("busy takes the icon's place and keeps the word", async () => {
    const { host } = await draw(<NsButton text="Shop.Pay" icon={<svg data-mark="" />} busy />, { catalog });
    const button = host.querySelector("button")!;

    expect(button.querySelector("[data-mark]")).toBeNull();
    expect(button.querySelector("[role=progressbar]")).not.toBeNull();
    expect(button.textContent).toContain("Pagar");
    expect(button.disabled).toBe(true);
  });

  it("draws no icon slot when given none, busy or not", async () => {
    const { host } = await draw(<NsButton text="Shop.Pay" disabled />, { catalog });
    const button = host.querySelector("button")!;

    expect(button.querySelector(".MuiButton-startIcon")).toBeNull();
    expect(button.disabled).toBe(true);
  });

  describe("onPress", () => {
    const refusal = new BusinessError({ code: "RequestFailed", title: "No se pudo", issues: [], status: 500 });

    async function press(host: HTMLElement) {
      await act(async () => {
        host.querySelector("button")!.click();
      });
    }

    it("is busy while it runs and refuses a second press", async () => {
      let finish!: () => void;
      const onPress = vi.fn(() => new Promise<void>((resolve) => (finish = resolve)));
      const { host } = await draw(<NsButton text="Shop.Pay" onPress={onPress} />, { catalog });

      await press(host);
      expect(host.querySelector("button")!.getAttribute("aria-busy")).toBe("true");
      host.querySelector("button")!.click();
      expect(onPress).toHaveBeenCalledTimes(1);

      await act(async () => finish());
      expect(host.querySelector("button")!.getAttribute("aria-busy")).toBeNull();
    });

    it("draws a rejected act as its refusal under the button, with a retry", async () => {
      const onPress = vi.fn(() => Promise.reject(refusal));
      const { host } = await draw(<NsButton text="Shop.Pay" onPress={onPress} />, { catalog });

      await press(host);

      expect(host.querySelector("[role=alert]")).not.toBeNull();
      expect(host.querySelector("button")!.disabled).toBe(false);

      await act(async () => {
        host.querySelector<HTMLButtonElement>("[role=alert] button")!.click();
      });
      expect(onPress).toHaveBeenCalledTimes(2);
    });

    it("clears the refusal when the next try passes", async () => {
      const onPress = vi.fn().mockRejectedValueOnce(refusal).mockResolvedValue(undefined);
      const { host } = await draw(<NsButton text="Shop.Pay" onPress={onPress} />, { catalog });

      await press(host);
      await press(host);

      expect(host.querySelector("[role=alert]")).toBeNull();
    });

    it("returns the focus to the act after it ran, and after its retry", async () => {
      const onPress = vi.fn().mockRejectedValueOnce(refusal).mockRejectedValueOnce(refusal);
      const { host } = await draw(<NsButton text="Shop.Pay" onPress={onPress} />, { catalog });
      const act1 = host.querySelector("button")!;

      act1.focus();
      await press(host);
      expect(document.activeElement).toBe(act1);

      const retry = host.querySelector<HTMLButtonElement>("[role=alert] button")!;
      retry.focus();
      await act(async () => {
        retry.click();
      });
      expect(document.activeElement).toBe(act1);
    });
  });
});
