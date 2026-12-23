// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack
// @vitest-environment happy-dom
/// <reference types="node" />

import { readFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// ns.js's grid cursor, run from its real text: the row a host opened takes the cursor in its
// first box that takes typing (nsapp.placeOpenRow, which NsTable and NsListEditor call after Add).
const stack = resolve(dirname(fileURLToPath(import.meta.url)), "../../..");
const nsJs = readFileSync(resolve(stack, "BaseServices/NSail.BaseServices.WebApp/wwwroot/ns.js"), "utf8");

function nsapp(): any {
  return (window as any).nsapp;
}

// happy-dom lays nothing out, so no element reports an offsetParent; a drawn box has one.
const drawn = Object.getOwnPropertyDescriptor(HTMLElement.prototype, "offsetParent");

function grid(open: boolean) {
  document.body.innerHTML = `
    <div class="ns-table-1"><table><tbody>
      <tr>
        <td class="ns-select"><input type="checkbox" id="tick-0"></td>
        <td>Tornillo</td>
      </tr>
      <tr>
        <td class="ns-select"><input type="checkbox" id="tick-1"></td>
        <td><input id="product"></td>
        <td>${open ? '<button class="ns-row-commit">Confirmar</button>' : ""}</td>
      </tr>
    </tbody></table></div>`;

  return document.getElementById("product") as HTMLInputElement;
}

beforeEach(() => {
  Object.defineProperty(HTMLElement.prototype, "offsetParent", { configurable: true, get: () => document.body });
  new Function(nsJs).call(window);
});

afterEach(() => {
  delete (window as any).nsapp;
  document.body.innerHTML = "";
  if (drawn)
    Object.defineProperty(HTMLElement.prototype, "offsetParent", drawn);
  else
    delete (HTMLElement.prototype as any).offsetParent;
});

describe("nsapp.placeOpenRow", () => {
  it("puts the cursor in the open row's first box, past the row's tick", async () => {
    const product = grid(true);
    const lookup = document.createElement("input");
    document.body.prepend(lookup);
    lookup.focus();

    await nsapp().placeOpenRow(".ns-table-1");

    expect(document.activeElement).toBe(product);
  });

  it("focuses the box once when the cursor is already there, as after Enter's own add", async () => {
    const product = grid(true);
    product.focus();
    const focus = vi.spyOn(product, "focus");

    await nsapp().placeOpenRow(".ns-table-1");

    expect(focus).not.toHaveBeenCalled();
    expect(document.activeElement).toBe(product);
  });

  it("moves no cursor when no row is open", async () => {
    grid(false);
    const lookup = document.createElement("input");
    document.body.prepend(lookup);
    lookup.focus();

    await nsapp().placeOpenRow(".ns-table-1");

    expect(document.activeElement).toBe(lookup);
  });
});
