// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

import { describe, expect, it } from "vitest";
import { defineEnum } from "./descriptors";
import { Strings, stackStrings } from "./strings";

const strings = new Strings("es", {
  ...stackStrings("es"),
  "Shop.Order": "Pedido",
  "Problems.Required.Number": "Poné el número",
  "Shop.Status.Open": "Abierto",
});

describe("Strings", () => {
  it("resolves an issue most specific first, then by code, then by the sender's message", () => {
    expect(strings.issue({ code: "Required", message: "x", source: "Number" })).toBe("Poné el número");
    expect(strings.issue({ code: "Required", message: "x", source: "Name" })).toBe("Obligatorio");
    expect(strings.issue({ code: "Unheard", message: "As sent" })).toBe("As sent");
  });

  it("fills named tokens and resolves the entity argument as a key", () => {
    expect(strings.issue({ code: "MaxLength", message: "x", arguments: { max: "5" } })).toBe("No más de 5 caracteres");
    expect(strings.issue({ code: "OutOfRange", message: "x", arguments: { from: "1", to: "7" } })).toBe("Tiene que estar entre 1 y 7");
    expect(new Strings("en", stackStrings("en")).issue({ code: "OutOfRange", message: "x", arguments: { from: "1", to: "7" } })).toBe("Must be between 1 and 7");
    expect(strings.issue({ code: "OutOfRange", message: "x", arguments: { field: "Qty" } })).toBe("Fuera de rango");
    expect(strings.issue({ code: "NotFound", message: "x", arguments: { entity: "Shop.Order" } })).toBe("No se encontró Pedido");
    expect(strings.issue({ code: "NotFound", message: "x", arguments: { entity: "Shop.Invoice" } })).toBe("No se encontró Invoice");
  });

  it("reads the at argument on the reader's clock in the app language", () => {
    const at = "2026-03-04T05:06:07Z";
    const expected = new Date(at).toLocaleString("es", { dateStyle: "short", timeStyle: "short" });

    expect(strings.issue({ code: "ConflictAt", message: "x", arguments: { at } })).toContain(expected);
  });

  it("writes the dates argument in the reader's padded short date", () => {
    const closed = (language: string, dates: string) => new Strings(language, { "Problems.ClosedOn": "closed on {dates}." }).issue({ code: "ClosedOn", message: "x", arguments: { dates } });

    expect(closed("es", "2026-12-25")).toBe("closed on 25/12/2026.");
    expect(closed("es", "2026-12-25, 2027-01-01")).toBe("closed on 25/12/2026, 01/01/2027.");
    expect(closed("en", "2026-12-25, 2027-01-01")).toBe("closed on 12/25/2026, 01/01/2027.");
    expect(closed("es", "soon")).toBe("closed on soon.");
    expect(closed("es", "2026-12-25, soon")).toBe("closed on 2026-12-25, soon.");
    expect(closed("es", "2026-02-30")).toBe("closed on 2026-02-30.");
    expect(closed("es", "")).toBe("closed on .");
  });

  it("writes an invariant decimal argument with the reader's separator", () => {
    const range = (language: string) => new Strings(language, { "Problems.Range": "from {min} to {max}" }).issue({ code: "Range", message: "x", arguments: { min: "-30.00", max: "30.00" } });

    expect(range("es")).toBe("from -30,00 to 30,00");
    expect(range("en")).toBe("from -30.00 to 30.00");
  });

  it("leaves identifiers and non-decimal text as sent", () => {
    const taken = (name: string, value: string) => new Strings("es", { "Problems.Taken": `taken {${name}}` }).issue({ code: "Taken", message: "x", arguments: { [name]: value } });

    expect(taken("value", "1.1")).toBe("taken 1.1");
    expect(taken("id", "10.50")).toBe("taken 10.50");
    expect(taken("code", "1.1.0")).toBe("taken 1.1.0");
    expect(taken("code", "1,234.56")).toBe("taken 1,234.56");
  });

  it("renders a missing key as itself and an enum value by its key", () => {
    expect(strings.translate("Shop.Nowhere")).toBe("Shop.Nowhere");
    expect(strings.enumValue(defineEnum("Shop.Status", ["Open", "Shipped"]), "Open")).toBe("Abierto");
    expect(strings.enumValue(defineEnum("Shop.Status", ["Open", "Shipped"]), "Shipped")).toBe("Shipped");
  });

  it("reads the Blazor catalog for the Stack's own sentences", () => {
    expect(strings.translate("Common.Submit")).toBe("Guardar");
    expect(strings.problem({ code: "Conflict", title: "x", issues: [] })).toBe("Conflicto de concurrencia");
    expect(strings.format("Mud.MudDataGridPager_InfoFormat", ["1", "10", "42"])).toBe("1-10 de 42");
  });

  it("reads a regional language as its base language's catalog", () => {
    expect(stackStrings("es-AR")).toEqual(stackStrings("es"));
    expect(stackStrings("fr")).toEqual(stackStrings("en"));
  });
});
