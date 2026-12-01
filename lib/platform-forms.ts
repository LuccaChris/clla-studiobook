export const formInput = "min-w-0 rounded-md border bg-background px-3 py-2";
export const primary = "rounded-md bg-primary px-4 py-2 text-sm font-medium text-primary-foreground disabled:opacity-50";
export const secondary = "rounded-md border px-3 py-2 text-sm font-medium disabled:opacity-50";
export const formLabel = "grid gap-1 text-sm font-medium";
export const panel = "space-y-4 rounded-xl border bg-card p-4 sm:p-5";

export const getValue = (data: FormData, name: string) => String(data.get(name) ?? "");

export const post = (path: string, body: unknown) => fetch(path, {
  method: "POST",
  headers: { "Content-Type": "application/json", "X-StudioBook": "1" },
  body: JSON.stringify(body),
  cache: "no-store",
});
