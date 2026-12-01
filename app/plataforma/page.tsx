import type { Metadata } from "next";

import PlatformPanel from "@/components/platform-panel";

export const metadata: Metadata = {
  title: "Plataforma | StudioBook",
  robots: { index: false, follow: false },
};

export default function PlatformPage() {
  return <main className="mx-auto min-h-screen max-w-5xl space-y-6 px-4 py-8 sm:px-6">
    <header className="space-y-1">
      <p className="text-sm text-muted-foreground">StudioBook · Área exclusiva do proprietário</p>
      <h1 className="text-3xl font-bold">Painel da plataforma</h1>
      <p className="text-sm text-muted-foreground">Gerencie os estabelecimentos e o acesso dos responsáveis.</p>
    </header>
    <PlatformPanel />
  </main>;
}
