import type { Metadata } from "next";
import "./globals.css";
import { ThemeProvider } from "@/components/ThemeProvider";
import { ToastProvider } from "@/components/ToastProvider";
import { InteractionEffects } from "@/components/InteractionEffects";
import { AppShell } from "@/components/AppShell";

export const metadata: Metadata = {
  title: "TimeNotch — 独立媒体片段时间轴中枢",
  description:
    "对标 CrossWatch 的独立媒体片段时间轴中枢：面向 Jellyfin、Silo、Tofa 与 .edl 生态的片头/片尾/前情/预告多模态识别、来源血缘治理、Git 静态中央库与差异化策略投射引擎。"
};

const THEME_INIT_SCRIPT = `(function(){try{var m=localStorage.getItem('timenotch.surface');var a=localStorage.getItem('timenotch.accent');var d=document.documentElement;var mode=(m==='light'||m==='dark')?m:'dark';d.dataset.theme=mode;var map={mint:['#14b8a6','#10b981','#0d9488','#0f766e','#2dd4bf','rgba(20,184,166,0.12)','rgba(45,212,191,0.16)','rgba(16,185,129,0.10)','rgba(45,212,191,0.30)','#052e2b'],amber:['#d97706','#b45309','#b45309','#b45309','#fbbf24','rgba(217,119,6,0.12)','rgba(245,158,11,0.16)','rgba(180,83,9,0.09)','rgba(217,119,6,0.28)','#ffffff'],cyan:['#06b6d4','#3b82f6','#0891b2','#0e7490','#22d3ee','rgba(6,182,212,0.12)','rgba(6,182,212,0.16)','rgba(59,130,246,0.10)','rgba(6,182,212,0.28)','#ffffff'],violet:['#7c3aed','#a855f7','#6d28d9','#6d28d9','#c4b5fd','rgba(124,58,237,0.11)','rgba(124,58,237,0.17)','rgba(168,85,247,0.09)','rgba(124,58,237,0.28)','#ffffff'],emerald:['#059669','#10b981','#047857','#047857','#34d399','rgba(5,150,105,0.11)','rgba(16,185,129,0.16)','rgba(16,185,129,0.09)','rgba(5,150,105,0.26)','#ffffff'],coral:['#ea580c','#dc2626','#c2410c','#c2410c','#fb923c','rgba(234,88,12,0.11)','rgba(234,88,12,0.16)','rgba(220,38,38,0.08)','rgba(234,88,12,0.26)','#ffffff'],rose:['#e11d48','#be123c','#be123c','#be123c','#fb7185','rgba(225,29,72,0.10)','rgba(244,63,94,0.16)','rgba(190,18,60,0.08)','rgba(225,29,72,0.26)','#ffffff']};var key=map[a]?a:'mint';var p=map[key];d.dataset.accent=key;var t=mode==='light'?p[3]:p[4];var s=mode==='light'?p[5]:p[6];['--accent','--tn-accent'].forEach(function(k){d.style.setProperty(k,p[0])});['--accent-2','--tn-accent-2'].forEach(function(k){d.style.setProperty(k,p[1])});['--accent-hover','--tn-accent-hover'].forEach(function(k){d.style.setProperty(k,p[2])});['--accent-text','--tn-accent-text'].forEach(function(k){d.style.setProperty(k,t)});['--accent-soft','--tn-accent-soft'].forEach(function(k){d.style.setProperty(k,s)});['--accent-soft-2','--tn-accent-soft-2'].forEach(function(k){d.style.setProperty(k,p[7])});['--accent-glow','--tn-accent-glow'].forEach(function(k){d.style.setProperty(k,p[8])});['--on-accent','--tn-on-accent'].forEach(function(k){d.style.setProperty(k,p[9])});}catch(e){}})();`;

export default function RootLayout({
  children
}: Readonly<{
  children: React.ReactNode;
}>) {
  return (
    <html lang="zh-CN" data-theme="dark" data-accent="mint" suppressHydrationWarning>
      <head>
        <script dangerouslySetInnerHTML={{ __html: THEME_INIT_SCRIPT }} />
      </head>
      <body>
        <ThemeProvider>
          <ToastProvider>
            <InteractionEffects />
            <AppShell>{children}</AppShell>
          </ToastProvider>
        </ThemeProvider>
      </body>
    </html>
  );
}
