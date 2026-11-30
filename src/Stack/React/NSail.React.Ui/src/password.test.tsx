// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack
// @vitest-environment happy-dom

import { act } from "react";
import { afterEach, describe, expect, it } from "vitest";
import { BusinessError, defineMessage, useForm } from "@nsail/stack";
import { NsForm, NsPasswordField } from "./index";
import { clear, draw } from "./app.test-support";

afterEach(clear);

interface SignIn {
  password?: string;
}

const SignIn = defineMessage<SignIn, SignIn>({
  name: "SignIn",
  key: "Iam.SignIn",
  area: "Iam",
  method: "POST",
  path: "api/iam/sign-in",
  fields: {
    password: { kind: "string", key: "Iam.SignIn.Password", binding: "body", required: true, minLength: 8, maxLength: 64 },
  },
});

const catalog = {
  "Iam.SignIn.Password": "Contraseña",
  "Iam.NewPassword": "Contraseña nueva",
  "Problems.Rejected": "La contraseña no es la de esta cuenta",
};

async function render(
  { autoComplete = "current-password", label, send, language }: { autoComplete?: "current-password" | "new-password"; label?: string; send?: () => Promise<void>; language?: string } = {},
) {
  let current: SignIn = {};

  function Screen() {
    const form = useForm(SignIn, {});

    current = form.value;

    return (
      <NsForm form={form} onSubmit={send ?? (async () => {})}>
        <NsPasswordField<SignIn> name="password" autoComplete={autoComplete} label={label} />
      </NsForm>
    );
  }

  const { host } = await draw(<Screen />, { catalog, language });
  const input = () => host.querySelector<HTMLInputElement>('input[name="password"]')!;
  const toggle = () => input().closest(".MuiInputBase-root")!.querySelector("button")!;

  return {
    host,
    input,
    toggle,
    value: () => current,
    caption: () => host.querySelector(`label[for="${CSS.escape(input().id)}"]`)?.textContent,
    issues: () => host.querySelector(`#${CSS.escape(input().getAttribute("aria-describedby") ?? "none")}`)?.textContent,
    type: async (text: string) => {
      const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!;

      await act(async () => {
        setter.call(input(), text);
        input().dispatchEvent(new Event("input", { bubbles: true }));
      });
    },
    press: async () => {
      await act(async () => {
        toggle().click();
      });
    },
    submit: async () => {
      await act(async () => {
        host.querySelector("form")!.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
      });
    },
  };
}

describe("NsPasswordField", () => {
  it("masks what is typed, and its control shows and hides it, named by the catalog", async () => {
    const screen = await render();

    await screen.type("s3cret-pass");

    expect(screen.input().type).toBe("password");
    expect(screen.toggle().getAttribute("aria-label")).toBe("Mostrar contraseña");

    await screen.press();

    expect(screen.input().type).toBe("text");
    expect(screen.input().value).toBe("s3cret-pass");
    expect(screen.toggle().getAttribute("aria-label")).toBe("Ocultar contraseña");

    await screen.press();

    expect(screen.input().type).toBe("password");
    expect(screen.value().password).toBe("s3cret-pass");
  });

  it("draws its control with the first character, since only what is typed is revealed", async () => {
    const screen = await render();

    expect(screen.input().closest(".MuiInputBase-root")!.querySelector("button")).toBeNull();

    await screen.type("s");

    expect(screen.toggle()).not.toBeNull();
  });

  it("names its control in the reader's language", async () => {
    const screen = await render({ language: "en" });

    await screen.type("s3cret-pass");

    expect(screen.toggle().getAttribute("aria-label")).toBe("Show password");

    await screen.press();

    expect(screen.toggle().getAttribute("aria-label")).toBe("Hide password");
  });

  it("asks the password manager for what its screen names", async () => {
    const signIn = await render();

    expect(signIn.input().getAttribute("autocomplete")).toBe("current-password");

    await clear();

    const reset = await render({ autoComplete: "new-password" });

    expect(reset.input().getAttribute("autocomplete")).toBe("new-password");
  });

  it("is labelled by its member's key, or the key it is given, and bounded by the message", async () => {
    const screen = await render();

    expect(screen.caption()).toContain("Contraseña");
    expect(screen.input().minLength).toBe(8);
    expect(screen.input().maxLength).toBe(64);
    expect(screen.input().required).toBe(true);

    await clear();

    expect((await render({ label: "Iam.NewPassword" })).caption()).toContain("Contraseña nueva");
  });

  it("draws its refusal under itself as it is typed, and drops it once the text passes", async () => {
    const screen = await render();

    await screen.type("short");

    expect(screen.input().getAttribute("aria-invalid")).toBe("true");
    expect(screen.issues()).toBeTruthy();

    await screen.type("long enough");

    expect(screen.input().getAttribute("aria-invalid")).not.toBe("true");
  });

  it("shows the server's refusal of its member under itself, worded by the catalog", async () => {
    const problem = { code: "InvalidModel", title: "Invalid", issues: [{ code: "Rejected", message: "Wrong password", source: "Password" }] };
    const screen = await render({ send: () => Promise.reject(new BusinessError(problem)) });

    await screen.type("long enough");
    await screen.submit();

    expect(screen.input().getAttribute("aria-invalid")).toBe("true");
    expect(screen.issues()).toBe("La contraseña no es la de esta cuenta");
  });
});
