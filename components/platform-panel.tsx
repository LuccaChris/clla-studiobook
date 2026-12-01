"use client";

import Link from "next/link";
import { type FormEvent,useCallback, useEffect, useState } from "react";

import { formInput, formLabel, getValue, panel, post,primary, secondary } from "@/lib/platform-forms";

type Studio = {
  slug: string; name: string; clientName: string; active: boolean; phone: string | null;
  email: string | null; accessLevel: "full" | "agenda_read" | null; temporary: boolean; accountEnabled: boolean;
};
type Credential = { email: string; password: string; expiresInHours: number };

const api = "/api/platform";
const accessName = { full: "Gestão completa", agenda_read: "Agenda somente leitura" };

function AccessSelect({ initial = "full" }: { initial?: NonNullable<Studio["accessLevel"]> }) {
  return <select className={formInput} name="accessLevel" defaultValue={initial}>
    <option value="full">{accessName.full}</option>
    <option value="agenda_read">{accessName.agenda_read}</option>
  </select>;
}

export default function PlatformPanel() {
  const [phase, setPhase] = useState<"loading" | "login" | "ready" | "error">("loading");
  const [studios, setStudios] = useState<Studio[]>([]);
  const [busy, setBusy] = useState(false);
  const [search, setSearch] = useState("");
  const [selected, setSelected] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const [message, setMessage] = useState("");
  const [credential, setCredential] = useState<Credential | null>(null);
  const [pending, setPending] = useState<"disable" | "reset" | null>(null);
  const studio = studios.find(({ slug }) => slug === selected);

  const reset = useCallback(() => {
    setStudios([]);
    setSelected(null);
    setCredential(null);
    setPending(null);
    setCreating(false);
    setPhase("login");
  }, []);

  const reload = useCallback(async (signal?: AbortSignal) => {
    const r = await fetch(api + "/studios", { cache: "no-store", signal });
    if (r.status === 401 || r.status === 403) { reset(); return false; }
    if (!r.ok) throw new Error();
    setStudios(await r.json());
    setPhase("ready");
    return true;
  }, [reset]);

  useEffect(() => {
    const controller = new AbortController();
    void Promise.resolve().then(() => reload(controller.signal)).catch(() => { if (!controller.signal.aborted) setPhase("error"); });
    return () => controller.abort();
  }, [reload]);

  async function submit(path: string, data: unknown, success: string, handle?: (r: Response) => Promise<void>) {
    if (busy) return;
    setBusy(true);
    setMessage("");
    try {
      const r = await post(api + path, data);
      if (r.status === 401 || r.status === 403) {
        reset();
        setMessage(path === "/login" ? "Confira seu e-mail e sua senha." : "Sua sessão terminou. Entre novamente.");
      } else if (!r.ok) {
        setMessage(r.status === 409 ? "O endereço do link ou o telefone já está em uso." :
          r.status === 429 ? "Muitas tentativas. Aguarde um minuto." :
          r.status === 404 ? "A área ainda não está configurada ou o cadastro não foi encontrado." :
          r.status === 400 ? "Confira os dados informados." : "Não foi possível concluir a operação.");
      } else if (path === "/logout") {
        reset();
      } else {
        await handle?.(r);
        try { await reload(); }
        catch { setMessage("Operação concluída, mas não consegui atualizar a lista."); return; }
        setMessage(success);
      }
    } catch { setMessage("Falha na conexão. Tente novamente."); }
    finally { setBusy(false); }
  }

  function form(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    return new FormData(event.currentTarget);
  }

  const note = message ? <p className="rounded-md border p-3 text-sm" role="status">{message}</p> : null;
  if (phase === "loading") return <p role="status">Carregando…</p>;
  if (phase === "error") return <button className={secondary} onClick={() => window.location.reload()}>Tentar novamente</button>;
  if (phase === "login") return <section className={panel + " max-w-sm"}>
    <h2 className="text-lg font-semibold">Entrar como proprietário</h2>
    <form className="grid gap-3" onSubmit={(e) => {
      const d = form(e);
      void submit("/login", { email: getValue(d, "email"), password: getValue(d, "password") }, "");
    }}>
      <label className={formLabel}>E-mail<input name="email" type="email" autoComplete="username" required className={formInput} /></label>
      <label className={formLabel}>Senha<input name="password" type="password" autoComplete="current-password" maxLength={128} required className={formInput} /></label>
      <button className={primary} disabled={busy}>Entrar</button>
    </form>
    {note}
  </section>;

  return <section className="space-y-4">
    <div className="flex flex-wrap gap-2">
      <button className={primary} disabled={busy} onClick={() => { setCreating(!creating); setCredential(null); setSelected(null); setPending(null); }}>Novo estabelecimento</button>
      <button className={secondary} disabled={busy} onClick={() => void submit("/logout", {}, "")}>Sair</button>
    </div>
    {note}
    {creating && <form className={panel} onSubmit={(e) => {
      const d = form(e);
      void submit("/studios", Object.fromEntries(d.entries()), "Estabelecimento criado e pausado. Configure o acesso e ative quando estiver pronto.", async (r) => {
        const item = await r.json() as { slug: string };
        setCreating(false);
        setSelected(item.slug);
      });
    }}>
      <h2 className="font-semibold">Cadastrar estabelecimento e cliente</h2>
      <div className="grid gap-3 sm:grid-cols-2">
        <label className={formLabel}>Nome do estabelecimento<input className={formInput} name="name" maxLength={100} required /></label>
        <label className={formLabel}>Nome do cliente responsável<input className={formInput} name="clientName" maxLength={120} required /></label>
        <label className={formLabel}>Telefone do estabelecimento com DDD<input className={formInput} name="phone" type="tel" maxLength={40} required /></label>
        <label className={formLabel}>Endereço<input className={formInput} name="address" maxLength={200} required /></label>
        <label className={formLabel}>Final do link (ex.: studio-lopes)<input className={formInput} name="slug" pattern="[a-z0-9]+(-[a-z0-9]+)*" maxLength={64} required /></label>
        <label className={formLabel}>Tipo<select className={formInput} name="layout">
          <option value="salon">Salão ou estúdio</option><option value="barbershop">Barbearia</option>
          <option value="clinic">Clínica</option><option value="nutrition">Nutrição</option>
        </select></label>
      </div>
      <button className={primary} disabled={busy}>Salvar cadastro</button>
    </form>}
    <div className="grid items-start gap-4 md:grid-cols-[minmax(0,1fr)_minmax(0,1.45fr)]">
      <div className={panel}>
        <label className={formLabel}>Buscar estabelecimento ou cliente<input className={formInput} value={search} onChange={(e) => setSearch(e.target.value)} /></label>
        <div className="space-y-2">
          {studios.filter((s) => [s.name, s.clientName, s.slug].some((value) => value.toLowerCase().includes(search.toLowerCase().trim()))).map((s) =>
            <button key={s.slug} disabled={busy} aria-pressed={s.slug === selected} className={secondary + " block w-full text-left aria-pressed:border-primary"} onClick={() => {
              setSelected(s.slug); setCredential(null); setPending(null); setCreating(false);
            }}><strong>{s.name}</strong><br />{s.active ? "Ativo" : "Pausado"}{s.clientName ? " · " + s.clientName : ""}</button>)}
          {studios.length === 0 && <p className="text-sm">Nenhum estabelecimento cadastrado.</p>}
        </div>
      </div>
      {studio && <div key={studio.slug} className={panel}>
        <h2 className="text-xl font-semibold">{studio.name}</h2>
        <p className="text-sm">{studio.active ? "Ativo" : "Pausado"} · {studio.phone ?? "Sem telefone"}</p>
        {studio.active && <Link className="text-sm underline" href={`/s/${studio.slug}/admin`}>Abrir painel do estabelecimento</Link>}
        <form className="grid gap-2" onSubmit={(e) => {
          const d = form(e);
          void submit(`/studios/${studio.slug}/client`, { clientName: getValue(d, "clientName") }, "Responsável atualizado.");
        }}>
          <label className={formLabel}>Cliente responsável<input className={formInput} name="clientName" defaultValue={studio.clientName} maxLength={120} required /></label>
          <button className={secondary + " justify-self-start"} disabled={busy}>Atualizar responsável</button>
        </form>
        {!pending && <button className={secondary} disabled={busy} onClick={() => {
          if (studio.active) setPending("disable");
          else void submit(`/studios/${studio.slug}/status`, { active: true }, "Estabelecimento ativado.");
        }}>{studio.active ? "Pausar estabelecimento" : "Ativar estabelecimento"}</button>}
        {pending === "disable" && <div className="space-y-2 rounded-md border p-3">
          <p className="text-sm">Pausar impede novos agendamentos e encerra o acesso administrativo. O histórico é preservado.</p>
          <button className={primary + " mr-2"} disabled={busy} onClick={() => void submit(`/studios/${studio.slug}/status`, { active: false }, "Estabelecimento pausado.", async () => setPending(null))}>Confirmar pausa</button>
          <button className={secondary} disabled={busy} onClick={() => setPending(null)}>Voltar</button>
        </div>}
        {studio.accessLevel && <form key={studio.accessLevel} className="grid gap-2 border-t pt-4" onSubmit={(e) => {
          const d = form(e);
          void submit(`/studios/${studio.slug}/permissions`, { accessLevel: getValue(d, "accessLevel") }, "Permissão atualizada.");
        }}>
          <label className={formLabel}>Permissão atual<AccessSelect initial={studio.accessLevel} /></label>
          <button className={secondary + " justify-self-start"} disabled={busy}>Salvar permissão</button>
        </form>}
        <form className="grid gap-2 border-t pt-4" onSubmit={(e) => {
          const d = form(e);
          void submit(`/studios/${studio.slug}/credentials`, {
            email: getValue(d, "email"), accessLevel: getValue(d, "accessLevel")
          }, "Login pronto. A senha é temporária.", async (r) => { setCredential(await r.json()); setPending(null); });
        }}>
          <h3 className="font-semibold">Login do estabelecimento</h3>
          {studio.email && <p className="break-all text-sm">{studio.email} · {studio.accountEnabled ? "Login ativo" : "Login bloqueado"}{studio.temporary ? " · troca inicial pendente" : ""}</p>}
          {(!studio.email || pending === "reset") && <>
            {studio.email && <p className="text-sm">A senha anterior e as sessões abertas deixam de funcionar ao gerar a nova senha.</p>}
            <label className={formLabel}>E-mail<input className={formInput} type="email" name="email" defaultValue={studio.email ?? ""} maxLength={254} required /></label>
            <label className={formLabel}>Permissão<AccessSelect initial={studio.accessLevel ?? undefined} /></label>
            <div className="flex flex-wrap gap-2">
              <button className={primary} disabled={busy}>Gerar senha temporária</button>
              {studio.email && <button type="button" className={secondary} disabled={busy} onClick={() => setPending(null)}>Voltar</button>}
            </div>
          </>}
          {studio.email && !pending && <button type="button" className={secondary + " justify-self-start"} disabled={busy} onClick={() => { setPending("reset"); setCredential(null); }}>Redefinir acesso</button>}
        </form>
        {studio.email && <button type="button" className={secondary} disabled={busy || !!pending} onClick={() => void submit(
          `/studios/${studio.slug}/account-status`, { active: !studio.accountEnabled },
          studio.accountEnabled ? "Login bloqueado. A página pública não foi alterada." : "Login liberado."
        )}>{studio.accountEnabled ? "Bloquear só o login" : "Liberar login"}</button>}
        {credential && <div className="space-y-2 rounded-md border p-3 text-sm" role="status">
          <strong>Senha temporária (mostrada só agora)</strong>
          <p className="break-all">Login: {credential.email}</p>
          <p className="select-all break-all font-mono">{credential.password}</p>
          <p>Validade: {credential.expiresInHours} horas. O responsável escolhe outra senha no primeiro acesso.</p>
          <div className="flex flex-wrap gap-2">
            <button className={secondary} onClick={() => void navigator.clipboard.writeText(credential.password).then(
              () => setMessage("Senha copiada."), () => setMessage("Selecione e copie a senha manualmente."))}>Copiar senha</button>
            <button className={secondary} onClick={() => setCredential(null)}>Ocultar</button>
          </div>
        </div>}
      </div>}
    </div>
  </section>;
}
