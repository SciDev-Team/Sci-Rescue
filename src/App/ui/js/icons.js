const paths = {
  usb: 'M8 3h8v6H8zM6 9h12v9l-3 3H9l-3-3zM10.5 5.5v1M13.5 5.5v1',
  disk: 'M5 3h14v18H5zM12 5.5a4.8 4.8 0 1 0 0 9.6 4.8 4.8 0 0 0 0-9.6M12 10.3h.01M8 18h3',
  chip: 'M2.5 7.5h19v9h-19zM6 10.5h4v3H6zM12.5 10.5h4v3h-4zM19 7.5v9',
  image: 'M6 3h9l4 4v14H6zM15 3v4h4M9 12h2v2H9zM13 12h2v2h-2zM9 16h2v2H9zM13 16h2v2h-2z',
  photo: 'M3 5h18v14H3zM3 16l5-5 4 4 3-3 6 5M16 9.5h.01',
  video: 'M3 6h12v12H3zM15 10l6-3v10l-6-3z',
  audio: 'M4 10v4M8 7v10M12 4v16M16 8v8M20 10v4',
  document: 'M6 3h9l4 4v14H6zM15 3v4h4M9 12h7M9 16h5',
  archive: 'M4 4h16v5H4zM5 9v11h14V9M10 13h4',
  other: 'M6 3h9l4 4v14H6zM15 3v4h4',
  all: 'M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z',
  folder: 'M3 6h7l2 2h9v11H3z',
  search: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14M16 16l5 5',
  list: 'M8 6h13M8 12h13M8 18h13M4 6h.01M4 12h.01M4 18h.01',
  close: 'M5 5l14 14M19 5L5 19',
  minimize: 'M5 12h14',
  maximize: 'M5 5h14v14H5z',
  restore: 'M5 8h11v11H5zM8 8V5h11v11h-3',
  pause: 'M8 5v14M16 5v14',
  play: 'M7 4l13 8-13 8z',
  stop: 'M6 6h12v12H6z',
  check: 'M4 12.5l5.5 5.5L20 7',
  warning: 'M12 3l10 18H2zM12 10v5M12 18h.01',
  lock: 'M5 11h14v10H5zM8 11V7a4 4 0 0 1 8 0v4',
  sun: 'M12 8a4 4 0 1 0 0 8 4 4 0 0 0 0-8M12 2v3M12 19v3M2 12h3M19 12h3M5 5l2 2M17 17l2 2M5 19l2-2M17 7l2-2',
  moon: 'M20 14.5A8.5 8.5 0 0 1 9.5 4 8.5 8.5 0 1 0 20 14.5z',
  info: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18M12 11v6M12 7.5h.01',
  back: 'M10 5l-7 7 7 7M3 12h18',
  down: 'M6 9l6 6 6-6',
  trash: 'M4 7h16M9 7V4h6v3M6 7l1 14h10l1-14',
  save: 'M12 3v12M7 10l5 5 5-5M4 20h16',
  expand: 'M14 4h6v6M20 4l-7 7M10 20H4v-6M4 20l7-7',
  reverse: 'M7 4v16M3 16l4 4 4-4M17 20V4M13 8l4-4 4 4',
  link: 'M8 16L18 6M10 6h8v8',
  update: 'M20 12a8 8 0 1 1-2.4-5.7M20 4v4.5h-4.5',
  unplug: 'M3 21l4-4M7 13l4 4-2 2a2.8 2.8 0 0 1-4 0 2.8 2.8 0 0 1 0-4zM21 3l-4 4M17 11l-4-4 2-2a2.8 2.8 0 0 1 4 0 2.8 2.8 0 0 1 0 4zM10 14l2-2M12 16l2-2'
};

const github = 'M12 1.8A10.4 10.4 0 0 0 8.7 22c.5.1.7-.2.7-.5v-1.9c-2.9.6-3.5-1.3-3.5-1.3-.5-1.2-1.2-1.5-1.2-1.5-.9-.7.1-.7.1-.7 1 .1 1.6 1.1 1.6 1.1.9 1.6 2.5 1.1 3 .9.1-.7.4-1.1.7-1.4-2.3-.3-4.8-1.2-4.8-5.2 0-1.1.4-2.1 1.1-2.8-.1-.3-.5-1.3.1-2.8 0 0 .9-.3 2.9 1.1a10 10 0 0 1 5.2 0c2-1.4 2.9-1.1 2.9-1.1.6 1.5.2 2.5.1 2.8.7.7 1.1 1.7 1.1 2.8 0 4-2.4 4.9-4.8 5.2.4.3.7 1 .7 1.9v2.9c0 .3.2.6.7.5A10.4 10.4 0 0 0 12 1.8z';

export function githubMark() {
  const svg = icon('other', 'icon--solid');
  svg.firstChild.setAttribute('d', github);
  return svg;
}

export function icon(name, className = '') {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('viewBox', '0 0 24 24');
  svg.setAttribute('class', `icon ${className}`);
  svg.setAttribute('aria-hidden', 'true');
  const p = document.createElementNS('http://www.w3.org/2000/svg', 'path');
  p.setAttribute('d', paths[name] ?? paths.other);
  svg.append(p);
  return svg;
}
