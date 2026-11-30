// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack
// @vitest-environment happy-dom

import { afterEach, describe, expect, it } from "vitest";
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
});
