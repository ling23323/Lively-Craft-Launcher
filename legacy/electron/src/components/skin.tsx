import React, { useEffect, useRef, useState } from 'react';

/**
 * 用 Minecraft 皮肤贴图（64×64 或 64×32）在前端合成一个正面/背面人物预览。
 * 只做 UV 裁切 + 像素放大，不依赖任何渲染库。
 */

type Model = 'classic' | 'slim';

interface Box {
  x: number;
  y: number;
  w: number;
  h: number;
  u: number;
  v: number;
  ow?: number;
  oh?: number;
  ou?: number;
  ov?: number;
}

function boxesFor(model: Model) {
  const armW = model === 'slim' ? 3 : 4;
  const armX = model === 'slim' ? 1.5 : 0;
  const leftArmX = model === 'slim' ? 11.5 : 12;
  const front: Box[] = [
    { x: 4, y: 0, w: 8, h: 8, u: 8, v: 8, ow: 8, oh: 8, ou: 40, ov: 8 },
    { x: 4, y: 8, w: 8, h: 12, u: 20, v: 20, ow: 8, oh: 12, ou: 20, ov: 36 },
    { x: armX, y: 8, w: armW, h: 12, u: 44, v: 20, ow: armW, oh: 12, ou: 44, ov: 36 },
    { x: leftArmX, y: 8, w: armW, h: 12, u: 36, v: 52, ow: armW, oh: 12, ou: 52, ov: 52 },
    { x: 4, y: 20, w: 4, h: 12, u: 4, v: 20, ow: 4, oh: 12, ou: 4, ov: 36 },
    { x: 8, y: 20, w: 4, h: 12, u: 20, v: 52, ow: 4, oh: 12, ou: 4, ov: 52 },
  ];
  const back: Box[] = [
    { x: 4, y: 0, w: 8, h: 8, u: 24, v: 8 },
    { x: 4, y: 8, w: 8, h: 12, u: 32, v: 20 },
    { x: armX, y: 8, w: armW, h: 12, u: 52, v: 20 },
    { x: leftArmX, y: 8, w: armW, h: 12, u: 44, v: 52 },
    { x: 4, y: 20, w: 4, h: 12, u: 12, v: 20 },
    { x: 8, y: 20, w: 4, h: 12, u: 28, v: 52 },
  ];
  return { front, back, armW };
}

/** 把 64×32 的旧版皮肤转换为 64×64 布局（补全左臂/左腿，镜像复制） */
function modernizeLegacy(image: HTMLImageElement): HTMLCanvasElement {
  const canvas = document.createElement('canvas');
  canvas.width = 64;
  canvas.height = 64;
  const ctx = canvas.getContext('2d')!;
  ctx.imageSmoothingEnabled = false;
  // 头部（含帽子层）
  ctx.drawImage(image, 0, 0, 32, 16, 0, 0, 32, 16);
  // 身体 + 右臂
  ctx.drawImage(image, 16, 16, 40, 16, 16, 16, 40, 16);
  // 右腿
  ctx.drawImage(image, 0, 16, 16, 16, 0, 16, 16, 16);

  // 镜像复制右臂 → 左臂
  const arm = document.createElement('canvas');
  arm.width = 16;
  arm.height = 16;
  arm.getContext('2d')!.drawImage(image, 40, 16, 16, 16, 0, 0, 16, 16);
  const flippedArm = document.createElement('canvas');
  flippedArm.width = 16;
  flippedArm.height = 16;
  const fa = flippedArm.getContext('2d')!;
  fa.translate(16, 0);
  fa.scale(-1, 1);
  fa.drawImage(arm, 0, 0);
  ctx.drawImage(flippedArm, 32, 48);

  // 镜像复制右腿 → 左腿
  const leg = document.createElement('canvas');
  leg.width = 16;
  leg.height = 16;
  leg.getContext('2d')!.drawImage(image, 0, 16, 16, 16, 0, 0, 16, 16);
  const flippedLeg = document.createElement('canvas');
  flippedLeg.width = 16;
  flippedLeg.height = 16;
  const fl = flippedLeg.getContext('2d')!;
  fl.translate(16, 0);
  fl.scale(-1, 1);
  fl.drawImage(leg, 0, 0);
  ctx.drawImage(flippedLeg, 16, 48);

  return canvas;
}

export function SkinFigure({
  src,
  size = 96,
  model = 'classic',
  facing = 'front',
  className,
}: {
  src?: string;
  size?: number;
  model?: Model;
  facing?: 'front' | 'back';
  className?: string;
}) {
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas || !src) return;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;
    const img = new Image();
    img.crossOrigin = 'anonymous';
    img.onload = () => {
      const s = 4; // 每单位像素
      canvas.width = 16 * s;
      canvas.height = 32 * s;
      ctx.imageSmoothingEnabled = false;
      ctx.clearRect(0, 0, canvas.width, canvas.height);
      const source: CanvasImageSource = img.height === 32 ? modernizeLegacy(img) : img;
      const { front, back } = boxesFor(model);
      const boxes = facing === 'front' ? front : back;
      for (const b of boxes) {
        ctx.drawImage(source, b.u, b.v, b.w, b.h, b.x * s, b.y * s, b.w * s, b.h * s);
        if (b.ow && b.ou !== undefined) {
          ctx.drawImage(source, b.ou, b.ov ?? 0, b.ow, b.oh ?? b.h, b.x * s, b.y * s, b.ow * s, (b.oh ?? b.h) * s);
        }
      }
      setFailed(false);
    };
    img.onerror = () => setFailed(true);
    img.src = src;
  }, [src, model, facing]);

  const width = (size * 16) / 32 + size * 0;
  return (
    <div
      className={className}
      style={{
        width: width,
        height: size,
        display: 'grid',
        placeItems: 'center',
        opacity: failed ? 0.25 : 1,
      }}
    >
      <canvas
        ref={canvasRef}
        style={{ width: '100%', height: '100%', imageRendering: 'pixelated' }}
      />
    </div>
  );
}

/** 从皮肤贴图中裁出头部（用于小头像） */
export function SkinHeadCanvas({ src, size = 32, className }: { src?: string; size?: number; className?: string }) {
  const ref = useRef<HTMLCanvasElement>(null);
  useEffect(() => {
    const canvas = ref.current;
    if (!canvas || !src) return;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;
    const img = new Image();
    img.crossOrigin = 'anonymous';
    img.onload = () => {
      const s = 8;
      canvas.width = 8 * s;
      canvas.height = 8 * s;
      ctx.imageSmoothingEnabled = false;
      ctx.clearRect(0, 0, canvas.width, canvas.height);
      ctx.drawImage(img, 8, 8, 8, 8, 0, 0, 8 * s, 8 * s);
      ctx.drawImage(img, 40, 8, 8, 8, 0, 0, 8 * s, 8 * s);
    };
    img.src = src;
  }, [src]);
  return <canvas ref={ref} className={className} style={{ width: size, height: size, imageRendering: 'pixelated' }} />;
}
