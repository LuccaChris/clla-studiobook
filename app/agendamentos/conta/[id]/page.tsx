import type { Metadata } from "next";
import Link from "next/link";
import { notFound } from "next/navigation";

import BookingDetails from "@/components/booking-details";
import Header from "@/components/header";

export const metadata: Metadata = { robots: { index: false, follow: false }, referrer: "no-referrer" };

export default async function AccountBooking({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  if (!/^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(id)) notFound();
  return <><Header /><main className="mx-auto max-w-3xl space-y-5 px-5 py-10">
    <Link href="/agendamentos" className="underline">Voltar a Meus agendamentos</Link>
    <h1 className="text-3xl font-bold">Detalhes do agendamento</h1>
    <BookingDetails accountId={id} />
  </main></>;
}
