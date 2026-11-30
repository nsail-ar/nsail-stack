// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack
// @vitest-environment happy-dom

import { act } from "react";
import { afterEach, describe, expect, it } from "vitest";
import { NsLink } from "./index";
import { clear, draw } from "./app.test-support";

afterEach(clear);

const catalog = { "Iam.SignIn.Google": "Ingresar con Google" };

// Material Symbols `login`, as the 960 grid draws it.
const glyph = "M480-144v-72h264v-528H480v-72h264q29.7 0 50.85 21.15Q816-773.7 816-744v528q0 29.7-21.15 50.85Q773.7-144 744-144H480Zm-72-168-51-51 81-81H144v-72h294l-81-81 51-51 168 168-168 168Z";

describe("NsLink", () => {
  it("draws its glyph on the 960 grid beside the catalog's word", async () => {
    const { host } = await draw(<NsLink href="/auth/google" text="Iam.SignIn.Google" icon={glyph} />, { catalog });
    const anchor = host.querySelector("a")!;
    const svg = anchor.querySelector("svg")!;

    expect(anchor.getAttribute("href")).toBe("/auth/google");
    expect(anchor.textContent).toBe("Ingresar con Google");
    expect(svg.getAttribute("viewBox")).toBe("0 -960 960 960");
    expect(svg.querySelector("path")!.getAttribute("d")).toBe(glyph);
    expect(svg.getAttribute("aria-hidden")).toBe("true");
  });

  it("keeps the fills a brand's mark hands it", async () => {
    const mark = [
      { d: "M0-960h480v480H0Z", fill: "#4285F4" },
      { d: "M480-480h480v480H480Z", fill: "#34A853" },
    ];
    const { host } = await draw(<NsLink href="/auth/google" text="Iam.SignIn.Google" icon={mark} variant="default" />, { catalog });
    const fills = [...host.querySelectorAll("a svg path")].map((path) => path.getAttribute("fill"));

    expect(fills).toEqual(["#4285F4", "#34A853"]);
  });

  it("is an anchor in every face, so a press and the keyboard follow its href", async () => {
    for (const variant of ["inline", "default", "primary"] as const) {
      const { host } = await draw(<NsLink href="/auth/google" text="Iam.SignIn.Google" icon={glyph} variant={variant} />, { catalog });
      const anchor = host.querySelector("a")!;

      expect(anchor.getAttribute("href")).toBe("/auth/google");
      expect(anchor.tabIndex).toBe(0);
      expect(anchor.textContent).toBe("Ingresar con Google");

      await clear();
    }
  });

  it("hands a plain press to the client's router and leaves a modified one to the browser", async () => {
    const followed: string[] = [];
    const { host } = await draw(<NsLink href="/account" text="Iam.SignIn.Google" variant="primary" onNavigate={(href) => followed.push(href)} />, { catalog });
    const anchor = host.querySelector("a")!;
    const plain = new MouseEvent("click", { bubbles: true, cancelable: true });
    const modified = new MouseEvent("click", { bubbles: true, cancelable: true, ctrlKey: true });

    await act(async () => {
      anchor.dispatchEvent(plain);
      anchor.dispatchEvent(modified);
    });

    expect(followed).toEqual(["/account"]);
    expect(plain.defaultPrevented).toBe(true);
    expect(modified.defaultPrevented).toBe(false);
  });
});
