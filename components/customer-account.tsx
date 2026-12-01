"use client";

import Link from "next/link";
import { type FormEvent, useCallback, useEffect, useState } from "react";

import ClientBookings from "@/components/client-bookings";
import { bookingDate } from "@/lib/client-bookings";
import { accountDetails, accountPost, accountRead, repeatService } from "@/lib/customer-account";
import { formInput, formLabel, getValue, panel, primary, secondary } from "@/lib/platform-forms";

type Item = {
  id: string; slug: string; name: string; serviceId: string | null; service: string;
  day: string; time: string; status: "upcoming" | "cancelled" | "past"; canRepeat: boolean;
};
type Favorite = { slug: string; name: string; address: string; active: boolean };
type Lists = { items: Item[]; hasMore: boolean; favorites: Favorite[] };
type Mode = "login" | "register" | "recover";

const status = { upcoming: "Confirmado", cancelled: "Cancelado", past: "Horário passado" };
const empty = { items: [], hasMore: false, favorites: [] } satisfies Lists;

export default function CustomerAccount() {
  const [username, setUsername] = useState<string | null | undefined>();
  const [mode, setMode] = useState<Mode>("login");
  const [page, setPage] = useState(1);
  const [lists, setLists] = useState<Lists | null>();
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [initFailed, setInitFailed] = useState(false);
  const [recovery, setRecovery] = useState("");
  const [deleting, setDeleting] = useState(false);
  const [refresh, setRefresh] = useState(0);

  const session = useCallback(async (signal?: AbortSignal) => {
    const r = await accountRead("/session", signal);
    if (r.status === 401 || r.status === 403) { setUsername(null); setLists(empty); return; }
    if (!r.ok) throw new Error();
    setLists(undefined);
    setUsername((await r.json()).username);
    setRefresh((value) => value + 1);
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    void Promise.resolve().then(() => session(controller.signal)).catch(() => { if (!controller.signal.aborted) setInitFailed(true); });
    return () => controller.abort();
  }, [session]);

  useEffect(() => {
    if (!username) return;
    const controller = new AbortController();
    void Promise.all([accountRead("/history?page=" + page, controller.signal), accountRead("/favorites", controller.signal)])
      .then(async ([history, favorites]) => {
        if (history.status === 401 || favorites.status === 401) { setUsername(null); setLists(empty); return; }
        if (!history.ok || !favorites.ok) throw new Error();
        const [data, saved] = await Promise.all([history.json(), favorites.json()]);
        if (!controller.signal.aborted) setLists({ ...data, favorites: saved });
      }).catch(() => { if (!controller.signal.aborted) setLists(null); });
    return () => controller.abort();
  }, [page, refresh, username]);

  async function send(path: string, data: object, form?: HTMLFormElement) {
    if (busy) return;
    setMessage(""); setBusy(true);
    try {
      const r = await accountPost(path, data);
      if (!r.ok) {
        setMessage(r.status === 409 && path === "/register" ? "Este nome de usuário já está em uso."
          : r.status === 429 ? "Muitas tentativas. Aguarde um minuto."
            : path === "/login" ? "Confira seu usuário e sua senha."
              : path === "/recover" ? "Confira seu usuário, a chave de recuperação e a nova senha."
                : path === "/delete" ? "Não foi possível excluir. Confira sua senha e tente novamente."
                  : "Não foi possível concluir. Confira os dados e tente novamente.");
        return;
      }
      form?.reset();
      if (path === "/register" || path === "/recover") {
        const data = await r.json() as { username: string; recoveryKey: string };
        setRecovery(data.recoveryKey);
        setMode("login");
        if (path === "/recover") { setUsername(null); setMessage("Senha redefinida. Entre com a nova senha."); }
      }
      if (path === "/logout" || path === "/delete") {
        setUsername(null); setLists(empty); setDeleting(false); setPage(1); setRecovery("");
        if (path === "/delete") setMessage("Conta excluída. Reservas existentes não foram canceladas.");
        return;
      }
      if (path === "/favorites") { setRefresh((value) => value + 1); return; }
      if (path !== "/recover") await session();
    } catch { setMessage("Falha de conexão. Tente novamente."); }
    finally { setBusy(false); }
  }

  function credentials(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    const d = new FormData(e.currentTarget);
    const password = getValue(d, "password");
    if (mode !== "login" && password !== getValue(d, "confirm")) {
      setMessage("As senhas não coincidem."); return;
    }
    void send("/" + mode, { username: getValue(d, "username"), password,
      ...(mode === "recover" ? { recoveryKey: getValue(d, "recoveryKey").trim() } : {}) }, e.currentTarget);
  }

  const selectMode = (value: Mode) => { setMode(value); setMessage(""); };
  const feedback = message && <p className="rounded-md border p-3 text-sm" role="status">{message}</p>;

  return <div className="space-y-6">
    {recovery && <section className={panel}>
      <h2 className="font-semibold">Guarde sua chave de recuperação</h2>
      <p className="text-sm">Ela aparece só agora. Guarde em um gerenciador de senhas. Sem ela, não há como redefinir a senha.</p>
      <code className="block select-all break-all rounded-md border p-3">{recovery}</code>
      <div className="flex flex-wrap gap-2">
        <button className={secondary} onClick={() => void navigator.clipboard.writeText(recovery).then(
          () => setMessage("Chave copiada."), () => setMessage("Selecione e copie a chave manualmente."))}>Copiar chave</button>
        <button className={secondary} onClick={() => setRecovery("")}>Já guardei</button>
      </div>
    </section>}
    {feedback}
    {username === undefined && (initFailed ? <p role="status">Não consegui verificar se você está conectado. <button className="underline" onClick={() => window.location.reload()}>Tentar novamente</button></p> : <p role="status">Carregando sua conta…</p>)}
    {username === null && <section className={panel}>
      <h2 className="text-xl font-semibold">Conta StudioBook <span className="text-sm font-normal">(opcional)</span></h2>
      <p>Reserve sem cadastro ou use uma conta para acessar seu histórico e favoritos em outro aparelho.</p>
      <div className="flex flex-wrap gap-2">
        <button aria-pressed={mode === "login"} className={secondary} onClick={() => selectMode("login")} disabled={busy}>Já tenho conta</button>
        <button aria-pressed={mode === "register"} className={secondary} onClick={() => selectMode("register")} disabled={busy}>Criar conta</button>
        <button aria-pressed={mode === "recover"} className={secondary} onClick={() => selectMode("recover")} disabled={busy}>Recuperar senha</button>
      </div>
      <form key={mode} className="grid max-w-md gap-3" onSubmit={credentials}>
        <label className={formLabel}>Nome de usuário<input className={formInput} name="username" autoComplete="username" autoCapitalize="none" spellCheck={false} minLength={3} maxLength={40} required /></label>
        {mode === "register" && <p className="text-sm">Use de 3 a 40 caracteres: letras sem acento, números, ponto, hífen ou sublinhado.</p>}
        {mode === "recover" && <label className={formLabel}>Chave de recuperação<input className={formInput} name="recoveryKey" type="password" minLength={64} maxLength={64} autoComplete="off" required /></label>}
        <label className={formLabel}>{mode === "recover" ? "Nova senha" : "Senha"}<input className={formInput} type="password" name="password" autoComplete={mode === "login" ? "current-password" : "new-password"} minLength={mode === "login" ? undefined : 12} maxLength={128} required /></label>
        {mode !== "login" && <label className={formLabel}>Confirme a senha (mínimo de 12 caracteres)<input className={formInput} type="password" name="confirm" minLength={12} maxLength={128} autoComplete="new-password" required /></label>}
        <button disabled={busy} className={primary + " justify-self-start"}>{mode === "login" ? "Entrar" : mode === "register" ? "Criar minha conta" : "Definir nova senha"}</button>
      </form>
      <p className="text-sm text-muted-foreground">A conta guarda seu histórico vinculado e favoritos. Não pedimos e-mail. Você pode excluir a conta sem cancelar as reservas já feitas.</p>
    </section>}
    {username && <>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p>Conta: <strong>{username}</strong></p>
        <button className={secondary} disabled={busy} onClick={() => void send("/logout", {})}>Sair da conta</button>
      </div>
      {lists === undefined && <p role="status">Buscando seus agendamentos…</p>}
      {lists === null && <button className={secondary} onClick={() => setRefresh((value) => value + 1)}>Não consegui carregar. Tentar novamente</button>}
      {lists && <>
        <section className={panel}>
          <h2 className="text-xl font-semibold">Histórico da conta</h2>
          {!lists.items.length && <p>Nenhuma reserva nesta página. As próximas reservas feitas enquanto você estiver conectado aparecem aqui.</p>}
          <ul className="divide-y">
            {lists.items.map((item) => <li key={item.id} className="flex flex-wrap items-center justify-between gap-3 py-3">
              <div><strong>{item.name}</strong><p>{item.service} · {bookingDate(item.day, item.time)}</p><p className="text-sm">{status[item.status]}</p></div>
              <div className="flex flex-wrap gap-2">
                <Link href={accountDetails(item.id)} className={secondary}>Ver detalhes</Link>
                {item.canRepeat && item.serviceId && <Link href={repeatService(item.slug, item.serviceId)} className={secondary}>Agendar de novo</Link>}
              </div>
            </li>)}
          </ul>
          {(page > 1 || lists.hasMore) && <div className="flex flex-wrap items-center gap-2">
            <button className={secondary} disabled={page <= 1} onClick={() => { setLists(undefined); setPage(page - 1); }}>Anterior</button>
            <span>Página {page}</span>
            <button className={secondary} disabled={!lists.hasMore} onClick={() => { setLists(undefined); setPage(page + 1); }}>Próxima</button>
          </div>}
        </section>
        <section className={panel}>
          <h2 className="text-xl font-semibold">Salões favoritos</h2>
          {!lists.favorites.length && <p>Abra a página de um salão e selecione «Salvar nos favoritos da conta».</p>}
          <ul className="divide-y">
            {lists.favorites.map((item) => <li key={item.slug} className="flex flex-wrap items-center justify-between gap-3 py-3">
              <div><strong>{item.name}</strong><p>{item.active ? item.address : "Estabelecimento indisponível"}</p></div>
              <div className="flex flex-wrap gap-2">
                {item.active && <Link href={"/s/" + encodeURIComponent(item.slug)} className={secondary}>Abrir salão</Link>}
                <button className={secondary} disabled={busy} aria-label={"Remover dos favoritos: " + item.name}
                  onClick={() => void send("/favorites", { slug: item.slug, saved: false })}>Remover</button>
              </div>
            </li>)}
          </ul>
        </section>
      </>}
      {!deleting ? <button className="text-sm underline" onClick={() => setDeleting(true)}>Excluir minha conta</button> :
        <form className={panel} onSubmit={(e) => {
          e.preventDefault(); const d = new FormData(e.currentTarget);
          void send("/delete", { password: getValue(d, "password") }, e.currentTarget);
        }}>
          <h2 className="font-semibold">Excluir conta e favoritos?</h2>
          <p>Seu histórico deixa de ficar vinculado à conta. A exclusão não cancela agendamentos nem remove os registros do estabelecimento. Seus links privados continuam válidos.</p>
          <label className={formLabel + " max-w-sm"}>Confirme sua senha<input className={formInput} name="password" type="password" maxLength={128} autoComplete="current-password" required /></label>
          <div className="flex gap-2"><button className={primary} disabled={busy}>Excluir conta</button><button className={secondary} disabled={busy} type="button" onClick={() => setDeleting(false)}>Voltar</button></div>
        </form>}
    </>}
    <details className={panel} open={!username}>
      <summary className="cursor-pointer font-semibold">Agendamentos salvos neste navegador</summary>
      <ClientBookings />
    </details>
  </div>;
}
