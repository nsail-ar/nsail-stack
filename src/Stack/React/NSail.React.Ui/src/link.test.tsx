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

  it("draws a brand's mark in the space it was drawn in, keeping its fills", async () => {
    const mark = {
      viewBox: "0 0 24 24",
      paths: [
        { d: "M0 0h12v12H0Z", fill: "#4285F4" },
        { d: "M12 12h12v12H12Z", fill: "#34A853" },
      ],
    };
    const { host } = await draw(<NsLink href="/auth/google" text="Iam.SignIn.Google" icon={mark} variant="default" />, { catalog });
    const fills = [...host.querySelectorAll("a svg path")].map((path) => path.getAttribute("fill"));

    expect(host.querySelector("a svg")!.getAttribute("viewBox")).toBe("0 0 24 24");
    expect(fills).toEqual(["#4285F4", "#34A853"]);
  });

  it("draws an address no door opens disabled and with no href, in every face", async () => {
    const inert = ["", "javascript:alert(1)", "JavaScript:alert(1)", "data:text/html,x", "vbscript:x", "java\tscript:alert(1)", "//evil.example", "/\\evil.example"];

    for (const href of inert) {
      for (const variant of ["inline", "default", "primary"] as const) {
        const { host } = await draw(<NsLink href={href} text="Iam.SignIn.Google" variant={variant} />, { catalog });

        expect(host.querySelector("[href]"), `${variant} ${JSON.stringify(href)}`).toBeNull();
        expect(host.textContent).toBe("Ingresar con Google");
        expect(host.querySelector("[aria-disabled='true'], button:disabled"), `${variant} ${JSON.stringify(href)}`).not.toBeNull();

        await clear();
      }
    }
  });

  it("follows an address of the client, a fragment and the schemes a door opens", async () => {
    for (const href of ["/account", "account", "#top", "https://accounts.example/o", "mailto:a@example.com", "tel:+541100000000", "otpauth://totp/x"]) {
      const { host } = await draw(<NsLink href={href} text="Iam.SignIn.Google" />, { catalog });

      expect(host.querySelector("a")!.getAttribute("href")).toBe(href);

      await clear();
    }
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
    const modified = ["ctrlKey", "metaKey", "shiftKey", "altKey"].map((key) => new MouseEvent("click", { bubbles: true, cancelable: true, [key]: true }));

    await act(async () => {
      anchor.dispatchEvent(plain);
      modified.forEach((event) => anchor.dispatchEvent(event));
    });

    expect(followed).toEqual(["/account"]);
    expect(plain.defaultPrevented).toBe(true);
    expect(modified.map((event) => event.defaultPrevented)).toEqual([false, false, false, false]);
  });
});
