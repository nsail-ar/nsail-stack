// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack
// @vitest-environment happy-dom

import { act } from "react";
import { afterEach, describe, expect, it } from "vitest";
import { BusinessError, defineMessage, useForm } from "@nsail/stack";
import { NsForm, NsSelect } from "./index";
import { clear, draw } from "./app.test-support";

afterEach(clear);

interface RequestDemo {
  product?: string;
  backup?: string | null;
}

const RequestDemo = defineMessage<RequestDemo, RequestDemo>({
  name: "RequestDemo",
  key: "Site.RequestDemo",
  area: "Site",
  method: "POST",
  path: "api/site/request-demo",
  fields: {
    product: { kind: "string", key: "Site.RequestDemo.Product", binding: "body", required: true },
    backup: { kind: "string", key: "Site.RequestDemo.Backup", binding: "body", nullable: true },
  },
});

const options = [
  { value: "optical", text: "Optical" },
  { value: "therapy", text: "Therapy" },
];

const catalog = {
  "Site.RequestDemo.Product": "Producto",
  "Site.RequestDemo.Backup": "Alternativa",
  "Site.Products": "Productos",
  "Problems.Unavailable": "No está a la venta",
};

async function render(initial: RequestDemo, { label, send }: { label?: string; send?: () => Promise<void> } = {}) {
  let current: RequestDemo = initial;

  function Screen() {
    const form = useForm(RequestDemo, initial);

    current = form.value;

    return (
      <NsForm form={form} onSubmit={send ?? (async () => {})}>
        <NsSelect<RequestDemo> name="product" options={options} label={label} />
        <NsSelect<RequestDemo> name="backup" options={options} />
      </NsForm>
    );
  }

  const { host } = await draw(<Screen />, { catalog });
  const select = (name: keyof RequestDemo) => host.querySelector<HTMLSelectElement>(`select[name="${name}"]`)!;

  return {
    host,
    select,
    value: () => current,
    caption: (name: keyof RequestDemo) => host.querySelector(`label[for="${CSS.escape(select(name).id)}"]`)?.textContent,
    texts: (name: keyof RequestDemo) => [...select(name).options].map((option) => option.textContent),
    pick: async (name: keyof RequestDemo, value: string) => {
      await act(async () => {
        select(name).value = value;
        select(name).dispatchEvent(new Event("change", { bubbles: true }));
      });
    },
    submit: async () => {
      await act(async () => {
        host.querySelector("form")!.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
      });
    },
  };
}

describe("NsSelect", () => {
  it("draws an outlined field labelled by its member's key, one option per entry", async () => {
    const screen = await render({ product: "therapy" });

    expect(screen.caption("product")).toContain("Producto");
    expect(screen.select("product").closest(".MuiTextField-root")?.querySelector(".MuiOutlinedInput-root")).not.toBeNull();
    expect(screen.texts("product")).toEqual(["Optical", "Therapy"]);
  });

  it("is labelled by the key it is given in place of the member's", async () => {
    const screen = await render({ product: "therapy" }, { label: "Site.Products" });

    expect(screen.caption("product")).toContain("Productos");
  });

  it("shows the form's value and sets the one picked", async () => {
    const screen = await render({ product: "therapy" });

    expect(screen.select("product").value).toBe("therapy");
    expect(screen.select("product").selectedOptions[0].textContent).toBe("Therapy");

    await screen.pick("product", "optical");

    expect(screen.value().product).toBe("optical");
    expect(screen.select("product").value).toBe("optical");
  });

  it("offers an empty first option to a nullable member and an unset one, none to a required one that holds a value", async () => {
    const set = await render({ product: "therapy", backup: "optical" });

    expect(set.texts("product")).toEqual(["Optical", "Therapy"]);
    expect(set.texts("backup")).toEqual(["", "Optical", "Therapy"]);

    await clear();

    const unset = await render({});

    expect(unset.texts("product")).toEqual(["", "Optical", "Therapy"]);
    expect(unset.select("product").value).toBe("");

    await unset.pick("backup", "therapy");
    await unset.pick("backup", "");

    expect(unset.value().backup).toBeNull();
  });

  it("marks itself invalid and shows its own check's refusal under itself", async () => {
    const screen = await render({});

    await screen.submit();

    const select = screen.select("product");
    const helper = screen.host.querySelector(`#${CSS.escape(select.getAttribute("aria-describedby") ?? "none")}`);

    expect(select.getAttribute("aria-invalid")).toBe("true");
    expect(helper?.textContent).toBeTruthy();
  });

  it("shows the server's refusal of its member under itself, worded by the catalog", async () => {
    const problem = { code: "InvalidModel", title: "Invalid", issues: [{ code: "Unavailable", message: "Not on sale", source: "Product" }] };
    const screen = await render({ product: "therapy" }, { send: () => Promise.reject(new BusinessError(problem)) });

    await screen.submit();

    const select = screen.select("product");
    const helper = screen.host.querySelector(`#${CSS.escape(select.getAttribute("aria-describedby") ?? "none")}`);

    expect(select.getAttribute("aria-invalid")).toBe("true");
    expect(helper?.textContent).toBe("No está a la venta");
    expect(screen.select("backup").getAttribute("aria-invalid")).not.toBe("true");
  });
});
