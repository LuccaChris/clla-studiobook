"use client";

import Link from "next/link";
import { useEffect, useState } from "react";

import { accountPost, accountRead } from "@/lib/customer-account";

export default function CustomerFavorite({ slug }: { slug: string }) {
  const [saved,setSaved]=useState<boolean | null>();
  const [busy,setBusy]=useState(false);
  const [message,setMessage]=useState("");
  useEffect(() => {
    const controller=new AbortController();
    void accountRead("/favorites",controller.signal).then(async (r) => {
      if (r.status === 401) { setSaved(null); return; }
      if (r.ok) setSaved((await r.json() as { slug: string }[]).some((item) => item.slug===slug));
    }).catch(() => {});
    return () => controller.abort();
  },[slug]);

  if (saved === undefined) return null;
  if (saved === null) return <p className="text-sm"><Link className="underline" href="/agendamentos">Entrar na conta</Link> para sincronizar favoritos. Você pode agendar sem conta.</p>;
  return <div className="space-y-2">
    <button type="button" className="rounded-lg border px-3 py-2 text-sm" aria-pressed={saved} disabled={busy} onClick={async () => {
      setBusy(true);setMessage("");
      try {
        const r=await accountPost("/favorites",{slug,saved:!saved});
        if (r.status === 401) setSaved(null);
        else if (r.ok) { setSaved(!saved);setMessage(saved?"Removido dos favoritos.":"Salvo nos favoritos da conta."); }
        else setMessage("Não consegui atualizar os favoritos. Confira se o salão está ativo e se você tem menos de 50 favoritos.");
      } catch { setMessage("Falha de conexão."); }
      finally { setBusy(false); }
    }}>{saved?"Remover dos favoritos da conta":"Salvar nos favoritos da conta"}</button>
    {message && <p role="status" className="text-sm">{message}</p>}
  </div>;
}
