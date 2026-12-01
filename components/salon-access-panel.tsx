"use client";

import { type FormEvent,useCallback, useEffect, useState } from "react";

import AdminPanel from "@/components/admin-panel";
import { formInput, formLabel, getValue, panel, post,primary, secondary } from "@/lib/platform-forms";

type Access = { accessLevel: "full" | "agenda_read"; mustChangePassword: boolean };
type Visit = { time: string; customer: string; service: string; status: string };

export default function SalonAccessPanel({ slug }: { slug: string }) {
  const base = "/api/salons/" + encodeURIComponent(slug);
  const [access, setAccess] = useState<Access | null | undefined>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [date, setDate] = useState(() => new Date().toLocaleDateString("sv-SE", { timeZone: "America/Sao_Paulo" }));
  const [visits, setVisits] = useState<Visit[] | null>(null);

  const load = useCallback(async (signal?: AbortSignal) => {
    const r = await fetch(base + "/admin/access", { signal, cache: "no-store" });
    if (r.status === 401 || r.status === 403) { setAccess(null); return; }
    if (!r.ok) throw new Error();
    setAccess(await r.json());
  }, [base]);

  useEffect(() => {
    const controller = new AbortController();
    void Promise.resolve().then(() => load(controller.signal)).catch(() => {
      if (!controller.signal.aborted) setError("Não foi possível conferir seu acesso.");
    });
    return () => controller.abort();
  }, [load]);

  useEffect(() => {
    if (!access || access.accessLevel !== "agenda_read" || access.mustChangePassword || !date) return;
    const controller = new AbortController();
    void fetch(base + "/admin/read-only-agenda?day=" + encodeURIComponent(date), { cache: "no-store", signal: controller.signal })
      .then(async (r) => {
        if (r.status === 401 || r.status === 403) { setAccess(null); setVisits(null); return; }
        if (!r.ok) throw new Error();
        setVisits(await r.json());
      }).catch(() => { if (!controller.signal.aborted) setError("Não foi possível consultar a agenda."); });
    return () => controller.abort();
  }, [access, base, date]);

  async function send(path: string, body: unknown) {
    if (busy) return;
    setBusy(true); setError(""); setNotice("");
    try {
      const r = await post(base + path, body);
      if (r.status === 429) { setError("Muitas tentativas. Aguarde um minuto."); return; }
      if (r.status === 401 || r.status === 403) {
        setAccess(null);
        setError(path === "/login" ? "Confira o e-mail, a senha e a validade do acesso." : "Seu acesso mudou. Entre novamente.");
        return;
      }
      if (!r.ok) { setError("Não foi possível concluir. Confira os dados e tente novamente."); return; }
      if (path === "/admin/logout") { setAccess(null); setVisits(null); }
      else {
        if (path === "/admin/change-temporary-password") { setAccess(null); setNotice("Senha definida. Entre com a nova senha."); }
        await load();
      }
    } catch { setError("Falha de conexão. Tente novamente."); }
    finally { setBusy(false); }
  }

  function read(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    return new FormData(e.currentTarget);
  }
  const feedback = <>{error && <p role="alert" className="text-sm">{error}</p>}{notice && <p role="status" className="text-sm">{notice}</p>}</>;
  const logout = <button type="button" disabled={busy} className={secondary} onClick={() => void send("/admin/logout", {})}>Sair</button>;
  if (access === undefined) return error ? <div>{feedback}<button className={secondary} onClick={() => window.location.reload()}>Tentar novamente</button></div> : <p role="status">Carregando painel administrativo…</p>;
  if (access === null) return <section className={panel + " max-w-md"}>
    <h2 className="font-semibold">Entrar no painel do estabelecimento</h2>
    <form className="grid gap-3" onSubmit={(e) => {
      const d = read(e); void send("/login", { email: getValue(d, "email"), password: getValue(d, "password") });
    }}>
      <label className={formLabel}>E-mail<input className={formInput} name="email" type="email" autoComplete="username" required /></label>
      <label className={formLabel}>Senha<input className={formInput} name="password" type="password" autoComplete="current-password" maxLength={128} required /></label>
      <button className={primary} disabled={busy}>Entrar</button>
    </form>
    {feedback}
  </section>;
  if (access.mustChangePassword) return <section className={panel + " max-w-md"}>
    <h2 className="font-semibold">Crie sua senha de acesso</h2>
    <p className="text-sm">Você precisa trocar a senha temporária antes de usar o painel.</p>
    <form className="grid gap-3" onSubmit={(e) => {
      const d = read(e);
      const password = getValue(d, "password");
      if (password !== getValue(d, "confirm")) { setError("As duas novas senhas precisam ser iguais."); return; }
      void send("/admin/change-temporary-password", { temporaryPassword: getValue(d, "temporaryPassword"), password });
    }}>
      <label className={formLabel}>Senha temporária<input className={formInput} name="temporaryPassword" type="password" autoComplete="current-password" maxLength={128} required /></label>
      <label className={formLabel}>Nova senha (mínimo de 16 caracteres)<input className={formInput} name="password" type="password" autoComplete="new-password" minLength={16} maxLength={128} required /></label>
      <label className={formLabel}>Confirme a nova senha<input className={formInput} name="confirm" type="password" autoComplete="new-password" minLength={16} maxLength={128} required /></label>
      <button className={primary} disabled={busy}>Definir senha</button>
    </form>
    {logout}{feedback}
  </section>;
  if (access.accessLevel === "full") return <AdminPanel slug={slug} onSessionEnd={() => { setAccess(null); setVisits(null); }} />;

  return <section className={panel}>
    <div className="flex flex-wrap items-start justify-between gap-2">
      <div><h2 className="font-semibold">Agenda · Somente leitura</h2><p className="text-sm">Seu acesso permite consultar os horários deste estabelecimento, sem editar.</p></div>
      {logout}
    </div>
    <label className={formLabel + " max-w-xs"}>Data<input className={formInput} type="date" value={date} onChange={(e) => {
      setDate(e.target.value); setVisits(null); setError("");
    }} /></label>
    {feedback}
    {date && !error && (visits === null ? <p role="status">Carregando agenda…</p> : visits.length === 0 ? <p>Nenhum agendamento neste dia.</p> :
      <ul className="divide-y">
        {visits.map((visit, i) => <li key={i} className="flex flex-wrap justify-between gap-x-3 py-2 text-sm">
          <span><strong>{visit.time}</strong> · {visit.customer} · {visit.service}</span>
          <span>{visit.status === "completed" ? "Concluído" : visit.status === "no_show" ? "Não compareceu" : "Agendado"}</span>
        </li>)}
      </ul>)}
  </section>;
}
