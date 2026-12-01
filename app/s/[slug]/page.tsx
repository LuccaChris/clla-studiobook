import { HeartPulse, Leaf, Scissors, Sparkles } from "lucide-react";
import Image from "next/image";
import Link from "next/link";

import CustomerFavorite from "@/components/customer-favorite";
import Header from "@/components/header";
import ReservationForm from "@/components/reservation-form";
import { getSalon } from "@/data/barbershop";
import { getSalonBrand } from "@/lib/salon-brand";
import { salonCategories } from "@/lib/salon-directory";

const salonIcons = { salon: Sparkles, barbershop: Scissors, clinic: HeartPulse, nutrition: Leaf };

export default async function SalonPage({ params, searchParams }: { params: Promise<{ slug: string }>; searchParams: Promise<{ servico?: string | string[] }> }) {
  const [{ slug }, { servico }] = await Promise.all([params,searchParams]);
  const selected = typeof servico === "string" ? servico : undefined;
  const salon = await getSalon(slug);
  const Icon = salonIcons[salon.layout] ?? Sparkles;
  const brand = getSalonBrand(slug);
  const cover = salon.imageUrl || brand?.cover || "";
  const hasCover = cover.startsWith("https://") ||
    (cover.startsWith("/") && !cover.startsWith("//"));

  return (
    <>
      <Header />
      <main className="salon-profile" data-layout={salon.layout} data-brand={brand ? slug : undefined}>
        <div className="salon-profile-inner">
          <Link className="salon-back" href="/">Voltar aos meus locais</Link>
          <header className="salon-identity">
            {hasCover && (
              <div className="salon-cover">
                <Image
                  src={cover}
                  alt=""
                  fill
                  preload={Boolean(brand)}
                  sizes="(max-width: 767px) 100vw, 50vw"
                  unoptimized
                />
              </div>
            )}
            <div className="salon-identity-text">
              {brand ? <span className="brand-monogram" aria-hidden>{brand.monogram}</span> : <Icon aria-hidden size={36} />}
              <p className="salon-category">{salonCategories[salon.layout]}</p>
              <h1>{salon.name}</h1>
              {brand && <p className="brand-tagline">{brand.tagline}</p>}
              <p>{salon.description}</p>
              <p className="salon-address">{salon.address}</p>
            </div>
          </header>
          <section id="agendamento" className="salon-reservation" aria-label="Agendamento">
            <ReservationForm key={selected} slug={slug} services={salon.services} initialService={selected} />
          </section>
          <CustomerFavorite key={slug} slug={slug} />
          <Link className="salon-admin-link" href={"/s/" + encodeURIComponent(slug) + "/admin"}>
            Área administrativa
          </Link>
        </div>
      </main>
    </>
  );
}
