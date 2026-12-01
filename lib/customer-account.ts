import { postJson } from "@/lib/calendar";

export const accountApi = "/api/salons/customer-account";
export const accountRead = (path: string, signal?: AbortSignal) => fetch(accountApi + path, { cache: "no-store", signal });
export const accountPost = (path: string, body: object) => postJson(accountApi + path, body);
export const accountDetails = (id: string) => "/agendamentos/conta/" + encodeURIComponent(id);
export const repeatService = (slug: string, serviceId: string) =>
  "/s/" + encodeURIComponent(slug) + "?" + new URLSearchParams({ servico: serviceId }) + "#agendamento";
