import type { Metadata } from "next";

import CustomerAccount from "@/components/customer-account";
import Header from "@/components/header";

export const metadata: Metadata = { robots: { index: false, follow: false } };

export default function Appointments() {
  return <>
    <Header />
    <main className="mx-auto max-w-4xl space-y-6 px-5 py-10">
      <h1 className="text-3xl font-bold tracking-tight">Meus agendamentos</h1>
      <CustomerAccount />
    </main>
  </>;
}
