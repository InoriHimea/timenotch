import type { Metadata } from "next";
import "./globals.css";
import { ThemeProvider } from "@/components/ThemeProvider";
import { AppShell } from "@/components/AppShell";

export const metadata: Metadata = {
  title: "TimeNotch — 独立媒体片段时间轴中枢",
  description:
    "对标 CrossWatch 的独立媒体片段时间轴中枢：面向 Jellyfin、Silo、Tofa 与 .edl 生态的片头/片尾/前情/预告多模态识别、来源血缘治理、Git 静态中央库与差异化策略投射引擎。"
};

const THEME_INIT_SCRIPT = `(function(){try{var m=localStorage.getItem('timenotch.surface');var a=localStorage.getItem('timenotch.accent');var d=document.documentElement;d.dataset.theme=(m==='light'||m==='dark')?m:'dark';var map={cyan:['#06b6d4','#3b82f6','#22d3ee','rgba(6,182,212,0.16)','rgba(59,130,246,0.14)','rgba(6,182,212,0.42)','#03131a'],violet:['#8b5cf6','#d946ef','#a78bfa','rgba(139,92,246,0.18)','rgba(217,70,239,0.14)','rgba(139,92,246,0.44)','#ffffff'],emerald:['#10b981','#06b6d4','#34d399','rgba(16,185,129,0.17)','rgba(6,182,212,0.14)','rgba(16,185,129,0.40)','#021912'],amber:['#f59e0b','#f97316','#fbbf24','rgba(245,158,11,0.17)','rgba(249,115,22,0.14)','rgba(245,158,11,0.42)','#1f1102'],coral:['#ff6b52','#ec4899','#ff8570','rgba(255,107,82,0.17)','rgba(236,72,153,0.14)','rgba(255,107,82,0.42)','#ffffff'],rose:['#f43f5e','#a855f7','#fb7185','rgba(244,63,94,0.17)','rgba(168,85,247,0.14)','rgba(244,63,94,0.42)','#ffffff']};var p=map[a]||map.cyan;d.dataset.accent=map[a]?a:'cyan';d.style.setProperty('--tn-accent',p[0]);d.style.setProperty('--tn-accent-2',p[1]);d.style.setProperty('--tn-accent-hover',p[2]);d.style.setProperty('--tn-accent-soft',p[3]);d.style.setProperty('--tn-accent-soft-2',p[4]);d.style.setProperty('--tn-accent-glow',p[5]);d.style.setProperty('--tn-on-accent',p[6]);}catch(e){}})();`;

export default function RootLayout({
  children
}: Readonly<{
  children: React.ReactNode;
}>) {
  return (
    <html lang="zh-CN" data-theme="dark" data-accent="cyan" suppressHydrationWarning>
      <head>
        <script dangerouslySetInnerHTML={{ __html: THEME_INIT_SCRIPT }} />
      </head>
      <body>
        <ThemeProvider>
          <AppShell>{children}</AppShell>
        </ThemeProvider>
      </body>
    </html>
  );
}
