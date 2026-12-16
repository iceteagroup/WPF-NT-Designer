// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

/**
 * The icons of the toolbox and the document outline (Phase 9c): 16x16 line drawings in the current text colour, so
 * they follow the theme, with one part (class "a") in the product colour, --nt-accent (WPF NT orange), so the
 * toolbox says which designer is open. Keys are lower-case element type names; unknown types get a generic element icon.
 */
const ICONS: Record<string, string> = {
  button: '<rect x="1.5" y="4.5" width="13" height="7" rx="1.5"/><path class="a" d="M5 8h6"/>',
  togglebutton: '<rect x="1.5" y="4.5" width="13" height="7" rx="3.5"/><circle class="a" cx="11" cy="8" r="2" fill="currentColor"/>',
  repeatbutton: '<rect x="1.5" y="4.5" width="13" height="7" rx="1.5"/><path class="a" d="M5.5 6.5 4 8l1.5 1.5M10.5 6.5 12 8l-1.5 1.5"/>',
  checkbox: '<rect x="2.5" y="2.5" width="11" height="11" rx="1"/><path class="a" d="m5 8 2 2 4-4"/>',
  radiobutton: '<circle cx="8" cy="8" r="5.5"/><circle class="a" cx="8" cy="8" r="2.2" fill="currentColor"/>',
  label: '<path d="M2.5 4.5h7l4 3.5-4 3.5h-7z"/><path class="a" d="M5 8h3.5"/>',
  textblock: '<path d="M3 3.5h10"/><path class="a" d="M8 3.5v9"/>',
  textbox: '<rect x="1.5" y="4.5" width="13" height="7" rx="1"/><path class="a" d="M4.5 6v4"/>',
  passwordbox: '<rect x="1.5" y="4.5" width="13" height="7" rx="1"/><g class="a" fill="currentColor"><circle cx="5" cy="8" r=".8"/><circle cx="8" cy="8" r=".8"/><circle cx="11" cy="8" r=".8"/></g>',
  combobox: '<rect x="1.5" y="4.5" width="13" height="7" rx="1"/><path d="M10.5 4.5v7"/><path class="a" d="M11.8 7.2 12.8 8.6l1-1.4"/>',
  slider: '<path d="M1.5 8h13"/><rect class="a" x="6" y="5" width="3" height="6" rx="1" fill="currentColor"/>',
  progressbar: '<rect x="1.5" y="5.5" width="13" height="5" rx="1"/><rect class="a" x="2.5" y="6.5" width="7" height="3" fill="currentColor"/>',
  image: '<rect x="1.5" y="2.5" width="13" height="11" rx="1"/><path d="m2 12 4-4 3 3 2-2 3 3"/><circle class="a" cx="11" cy="5.5" r="1.2" fill="currentColor"/>',
  separator: '<path class="a" d="M1.5 8h13"/><path d="M1.5 5h4M1.5 11h4"/>',
  listbox: '<rect x="1.5" y="1.5" width="13" height="13" rx="1"/><path class="a" d="M4 5h8"/><path d="M4 8h8M4 11h8"/>',
  listview: '<rect x="1.5" y="1.5" width="13" height="13" rx="1"/><path d="M6 5h6M6 8h6M6 11h6"/><path class="a" d="M3.5 5h.5M3.5 8h.5M3.5 11h.5"/>',
  treeview: '<path d="M3 2.5v9h3M3 6.5h3"/><rect class="a" x="7" y="4.5" width="6" height="4" rx=".5"/><rect x="7" y="9.5" width="6" height="4" rx=".5"/>',
  datagrid: '<rect class="a" x="2" y="3" width="12" height="3" fill="currentColor" stroke="none"/><rect x="1.5" y="2.5" width="13" height="11" rx="1"/><path d="M1.5 6h13M1.5 9.5h13M6 6v7.5M10.5 6v7.5"/>',
  tabcontrol: '<path d="M5.5 4.5h-4v9h13v-9h-4"/><path class="a" d="M5.5 4.5l1-2h3l1 2"/>',
  tabitem: '<path d="M2.5 12.5v-7M13.5 5.5v7"/><path class="a" d="M2.5 5.5l2-2h7l2 2"/>',
  menu: '<rect class="a" x="1.5" y="3.5" width="13" height="3" rx=".5"/><path d="M3 9h6M3 12h6"/>',
  menuitem: '<path class="a" d="M3 8h10"/><path d="M3 5h6"/>',
  toolbar: '<rect x="1.5" y="4.5" width="13" height="7" rx="1"/><rect class="a" x="3.5" y="6.5" width="3" height="3"/><rect x="8" y="6.5" width="3" height="3"/>',
  statusbar: '<rect x="1.5" y="9.5" width="13" height="4" rx=".5"/><path d="M5.5 9.5v4"/><path class="a" d="M7.5 11.5h5"/>',
  border: '<rect x="2" y="2" width="12" height="12" rx="2"/><path class="a" d="M2 6.5V4a2 2 0 0 1 2-2h2.5"/>',
  grid: '<rect x="1.5" y="1.5" width="13" height="13"/><path d="M1.5 6h13M1.5 10h13M6 1.5v13M10 1.5v13"/><rect class="a" x="6.5" y="6.5" width="3" height="3" fill="currentColor" stroke="none"/>',
  canvas: '<rect x="1.5" y="1.5" width="13" height="13"/><rect class="a" x="4" y="4" width="4" height="3"/><circle cx="10.5" cy="10.5" r="1.8"/>',
  stackpanel: '<rect x="2.5" y="1.5" width="11" height="3.5"/><rect class="a" x="2.5" y="6.25" width="11" height="3.5"/><rect x="2.5" y="11" width="11" height="3.5"/>',
  dockpanel: '<rect class="a" x="2" y="5.5" width="2.5" height="8.5" fill="currentColor" stroke="none"/><rect x="1.5" y="1.5" width="13" height="13"/><path d="M1.5 5h13M5 5v9.5"/>',
  wrappanel: '<rect x="1.5" y="2.5" width="4" height="4"/><rect x="6.5" y="2.5" width="4" height="4"/><rect x="1.5" y="9.5" width="4" height="4"/><path class="a" d="M12 4.5h2v6H8"/>',
  uniformgrid: '<rect x="2" y="2" width="5" height="5"/><rect x="9" y="2" width="5" height="5"/><rect x="2" y="9" width="5" height="5"/><rect class="a" x="9" y="9" width="5" height="5"/>',
  groupbox: '<path d="M5 3.5H1.5v10h13v-10H11"/><path class="a" d="M6 3.5h4"/>',
  expander: '<rect x="1.5" y="1.5" width="13" height="13" rx="1"/><path class="a" d="m4 5 2 2 2-2"/><path d="M1.5 9h13"/>',
  scrollviewer: '<rect x="1.5" y="1.5" width="13" height="13"/><path d="M11.5 1.5v13"/><rect class="a" x="12.3" y="4" width="1.4" height="4" fill="currentColor"/>',
  viewbox: '<rect x="1.5" y="1.5" width="13" height="13"/><path class="a" d="M4 12 12 4M8.5 4H12v3.5M7.5 12H4V8.5"/>',
  rectangle: '<rect class="a" x="2.5" y="4.5" width="11" height="7" fill="currentColor" stroke="none" fill-opacity=".35"/><rect x="2" y="4" width="12" height="8"/>',
  ellipse: '<ellipse class="a" cx="8" cy="8" rx="5.5" ry="4" fill="currentColor" stroke="none" fill-opacity=".35"/><ellipse cx="8" cy="8" rx="6" ry="4.5"/>',
  line: '<path d="M2.5 13.5 13.5 2.5"/><g class="a" fill="currentColor" stroke="none"><circle cx="2.5" cy="13.5" r="1.4"/><circle cx="13.5" cy="2.5" r="1.4"/></g>',
  // Phase 16o.
  calendar: '<rect x="1.5" y="2.5" width="13" height="12" rx="1"/><path d="M1.5 5.5h13"/><path class="a" d="M5 1v3M11 1v3"/><path d="M4 8h1M7.5 8h1M11 8h1M4 11h1M7.5 11h1"/>',
  datepicker: '<rect x="1.5" y="4.5" width="13" height="7" rx="1"/><g class="a"><rect x="9.5" y="6" width="3.5" height="4"/><path d="M9.5 7.2h3.5"/></g>',
  richtextbox: '<rect x="1.5" y="1.5" width="13" height="13" rx="1"/><path d="M4 5h8M4 8h5M4 11h7"/><path class="a" d="M10.5 8h1.5" stroke-width="2"/>',
  scrollbar: '<rect x="5.5" y="1.5" width="5" height="13" rx="1"/><rect class="a" x="6.8" y="5" width="2.4" height="4" fill="currentColor"/>',
  contentcontrol: '<rect x="1.5" y="2.5" width="13" height="11" rx="1"/><rect class="a" x="4.5" y="5.5" width="7" height="5" stroke-dasharray="1.5 1"/>',
  gridsplitter: '<rect x="1.5" y="1.5" width="13" height="13"/><path class="a" d="M8 1.5v13" stroke-width="2.2"/><path d="m4.5 6.5-1.5 1.5 1.5 1.5M11.5 6.5 13 8l-1.5 1.5"/>',
  popup: '<rect x="1.5" y="6.5" width="9" height="7" rx="1"/><path class="a" d="M5.5 6.5v-3a1 1 0 0 1 1-1h7a1 1 0 0 1 1 1v5a1 1 0 0 1-1 1h-3"/>',
  toolbartray: '<rect x="1.5" y="2.5" width="13" height="11" rx="1"/><path d="M1.5 8h13"/><path class="a" d="M4 5.2h4M4 10.8h6"/>',
  documentviewer: '<path d="M3.5 1.5h6l3 3v10h-9z"/><path d="M9.5 1.5v3h3"/><path class="a" d="M5.5 8h5M5.5 10.5h5"/><path d="M1.5 4v9"/>',
  flowdocumentreader: '<path d="M8 3.5c-1.5-1-4-1.5-6.5-1v10.5c2.5-.5 5 0 6.5 1 1.5-1 4-1.5 6.5-1V2.5c-2.5-.5-5 0-6.5 1z"/><path class="a" d="M8 3.5V14"/>',
  flowdocumentscrollviewer: '<path d="M2.5 1.5h7v13h-7z"/><path d="M4 4.5h4M4 7h4M4 9.5h4"/><path d="M12.5 1.5v13"/><rect class="a" x="11.8" y="3.5" width="1.4" height="4" fill="currentColor"/>',
  flowdocumentpageviewer: '<path d="M2.5 1.5h8v10h-8z"/><path d="M4 4.5h5M4 7h5"/><path class="a" d="M5 12.5 4 13.5l1 1M8 12.5l1 1-1 1"/>',
  frame: '<rect x="1.5" y="1.5" width="13" height="13" rx="1"/><path d="M1.5 4.5h13M5 8h6M5 10.5h4"/><path class="a" d="M4.5 2.2 3.5 3l1 .8"/>',
  mediaelement: '<rect x="1.5" y="2.5" width="13" height="11" rx="1"/><path class="a" d="M6.5 5.5v5l4-2.5z" fill="currentColor"/>',
  inkcanvas: '<path class="a" d="M2 12c2-4 3.5-4 4.5-1.5S9 13 10.5 9 13 5 14 6"/><path d="m11 2.5 2.5 2.5"/>',
  viewport3d: '<path d="M8 1.5 14 5v6l-6 3.5L2 11V5z"/><path d="M2 5l6 3.5L14 5M8 8.5v6"/><circle class="a" cx="8" cy="8.5" r="1" fill="currentColor"/>',
  polygon: '<path d="M8 2.5 14 7l-2.5 6.5h-7L2 7z"/><circle class="a" cx="8" cy="2.5" r="1.4" fill="currentColor" stroke="none"/>',
  polyline: '<path d="M1.5 12.5 5 5l4 6 5.5-8"/><g class="a" fill="currentColor" stroke="none"><circle cx="5" cy="5" r="1.3"/><circle cx="9" cy="11" r="1.3"/></g>',
  path: '<path d="M2 13C4 3 8 3 9 8s4 5 5-5"/><circle class="a" cx="9" cy="8" r="1.4" fill="currentColor" stroke="none"/>',
  usercontrol: '<rect x="1.5" y="2.5" width="13" height="11" rx="1"/><g class="a"><circle cx="8" cy="7" r="2"/><path d="M4.5 12c.7-1.8 2-2.5 3.5-2.5s2.8.7 3.5 2.5"/></g>',
  window: '<rect class="a" x="2" y="3" width="12" height="2.5" fill="currentColor" stroke="none"/><rect x="1.5" y="2.5" width="13" height="11" rx="1"/><path d="M1.5 5.5h13"/>',
  page: '<path d="M3.5 1.5h6l3 3v10h-9z"/><path class="a" d="M9.5 1.5v3h3"/>',
  definition: '<path d="M2 4h12M2 12h12" stroke-dasharray="2 1.5"/><path class="a" d="M2 8h12" stroke-dasharray="2 1.5"/>',
  resources: '<path d="M3 2.5h10v11H3z"/><path class="a" d="M5.5 5.5h5M5.5 8h5M5.5 10.5h3"/>',
  custom: '<path d="M8 1.5 14 5v6l-6 3.5L2 11V5z"/><path class="a" d="M2 5l6 3.5L14 5M8 8.5v6"/>',
  element: '<path d="m5.5 4-4 4 4 4"/><path class="a" d="m10.5 4 4 4-4 4"/>',
  // WpfNt.Modern's controls: the artwork MAUI NT's designer draws for its Modern controls where it has one, so the
  // designers match.
  actioncard: '<rect x="1.5" y="2" width="13" height="12" rx="1.5"/><path d="M4 5h8M4 7.5h5"/><rect class="a" x="8" y="10" width="4.5" height="2" rx=".8"/>',
  activitytimeline: '<path d="M4 2.5v11"/><circle class="a" cx="4" cy="4" r="1.3" fill="currentColor"/><circle cx="4" cy="8" r="1.3" fill="currentColor"/><circle cx="4" cy="12" r="1.3"/><path d="M7 4h6M7 8h5M7 12h4"/>',
  approvaltrail: '<path d="M5.5 8h1M9.5 8h1"/><circle class="a" cx="3.5" cy="8" r="2"/><path class="a" d="m2.6 8 .7.7 1.2-1.3"/><circle cx="8" cy="8" r="1.5"/><circle cx="12.5" cy="8" r="2"/>',
  autosuggestbox: '<rect x="1.5" y="2" width="13" height="5" rx="1"/><path class="a" d="M4 4.5h4"/><rect x="1.5" y="8.5" width="13" height="5.5" rx=".5"/><path d="M4 11.2h7"/>',
  avatar: '<circle cx="8" cy="8" r="6.5"/><circle class="a" cx="8" cy="6.5" r="2"/><path class="a" d="M4.5 12.5c.8-1.6 2-2.3 3.5-2.3s2.7.7 3.5 2.3"/>',
  avatargroup: '<circle cx="4.5" cy="8" r="3"/><circle class="a" cx="8" cy="8" r="3"/><circle cx="11.5" cy="8" r="3"/>',
  chartview: '<path d="M2 2v12h12"/><rect class="a" x="4.5" y="8" width="2" height="5" fill="currentColor" stroke="none"/><rect x="8" y="5" width="2" height="8"/><rect x="11.5" y="9.5" width="2" height="3.5"/>',
  chipgroup: '<rect x="1.5" y="2.5" width="6" height="4" rx="2"/><rect class="a" x="8.5" y="2.5" width="6" height="4" rx="2"/><rect x="1.5" y="9.5" width="8" height="4" rx="2"/>',
  chiplabel: '<rect x="1.5" y="5" width="13" height="6" rx="3"/><circle class="a" cx="4.5" cy="8" r="1" fill="currentColor"/><path d="m10.3 6.8 2.4 2.4m0-2.4-2.4 2.4"/>',
  colorpicker: '<rect x="1.5" y="1.5" width="10" height="10" rx="1"/><path d="M1.5 11.5 11.5 1.5"/><path d="M13.5 1.5v10"/><circle class="a" cx="5" cy="14" r="1.2" fill="currentColor"/><path class="a" d="M7.5 14h6"/>',
  diffviewer: '<rect x="1.5" y="2" width="6" height="12" rx=".5"/><rect x="8.5" y="2" width="6" height="12" rx=".5"/><path d="M3 5h3M10 5h3M3 9h3"/><path class="a" d="M11.5 7.5v3M10 9h3"/>',
  dropzone: '<rect x="1.5" y="1.5" width="13" height="13" rx="1.5" stroke-dasharray="2 1.5"/><path class="a" d="M8 4.5v6M5.5 8 8 10.5 10.5 8"/>',
  emptystate: '<rect x="1.5" y="2.5" width="13" height="11" rx="1.5" stroke-dasharray="2 1.5"/><circle class="a" cx="8" cy="7" r="2"/><path d="M5.5 11h5"/>',
  ganttview: '<path d="M2 2v12"/><rect x="3.5" y="3" width="5" height="2.5"/><rect class="a" x="6" y="6.8" width="6" height="2.5" fill="currentColor" stroke="none"/><rect x="9" y="10.5" width="5" height="2.5"/>',
  heatmapcalendar: '<rect x="1.5" y="1.5" width="3.5" height="3.5"/><rect class="a" x="6.25" y="1.5" width="3.5" height="3.5" fill="currentColor"/><rect x="11" y="1.5" width="3.5" height="3.5"/><rect class="a" x="1.5" y="6.25" width="3.5" height="3.5" fill="currentColor"/><rect x="6.25" y="6.25" width="3.5" height="3.5"/><rect x="11" y="6.25" width="3.5" height="3.5" fill="currentColor"/><rect x="1.5" y="11" width="3.5" height="3.5"/><rect x="6.25" y="11" width="3.5" height="3.5"/><rect class="a" x="11" y="11" width="3.5" height="3.5" fill="currentColor"/>',
  infobar: '<rect x="1.5" y="4.5" width="13" height="7" rx="1"/><path class="a" d="M4.5 7.6v2.4M4.5 6.2v.01"/><path d="M7 8h5"/>',
  kanbanboard: '<path d="M5.5 2v12M10.5 2v12"/><rect x="1.5" y="3" width="3" height="2.5"/><rect x="1.5" y="6.5" width="3" height="2.5"/><rect class="a" x="6.5" y="3" width="3" height="2.5"/><rect x="11.5" y="3" width="3" height="2.5"/><rect x="11.5" y="6.5" width="3" height="2.5"/>',
  kpipanel: '<rect x="1.5" y="2.5" width="13" height="11" rx="1.5"/><path d="M4 6h5" stroke-width="2"/><path class="a" d="m4 11 2.5-2 2 1.5L12 7"/>',
  mapview: '<path d="m1.5 4 4-1.5 5 1.5 4-1.5V12l-4 1.5-5-1.5-4 1.5z"/><path d="M5.5 2.5V12M10.5 4v9.5"/><path class="a" d="M8 10S6.2 8.3 6.2 7.1a1.8 1.8 0 0 1 3.6 0C9.8 8.3 8 10 8 10z"/>',
  meterbar: '<rect x="1.5" y="6" width="13" height="4" rx="2"/><path class="a" d="M3.5 8h6" stroke-width="2"/><path d="M11.5 4.5v7"/>',
  numericupdown: '<rect x="1.5" y="4.5" width="13" height="7" rx="1"/><path d="M10.5 4.5v7M4 8h3"/><path class="a" d="m11.6 7 .9-1 .9 1m-1.8 2 .9 1 .9-1"/>',
  orgchart: '<rect class="a" x="6" y="1.5" width="4" height="3"/><rect x="1.5" y="11" width="4" height="3"/><rect x="10.5" y="11" width="4" height="3"/><path d="M8 4.5v3M3.5 11V7.5h9V11"/>',
  querybuilder: '<path d="M2 2.5h12L9.5 8v4.5l-3 1.5V8z"/><path class="a" d="M4.5 5h7"/>',
  radialgauge: '<path d="M2.5 11.5a5.5 5.5 0 1 1 11 0"/><path class="a" d="m8 11.5 3-4"/><circle cx="8" cy="11.5" r=".9" fill="currentColor"/>',
  ratingcontrol: '<path class="a" d="m8 1.8 1.9 3.9 4.3.6-3.1 3 .7 4.3L8 11.6l-3.8 2 .7-4.3-3.1-3 4.3-.6z"/>',
  schedulerview: '<rect x="1.5" y="2.5" width="13" height="12" rx="1"/><path d="M1.5 5.5h13M6 5.5v9M10.5 5.5v9"/><rect class="a" x="6.5" y="7.5" width="3.5" height="3" fill="currentColor" stroke="none"/>',
  segmentedbutton: '<rect x="1.5" y="4.5" width="13" height="7" rx="1.5"/><path d="M5.8 4.5v7M10.2 4.5v7"/><rect class="a" x="6.3" y="5.5" width="3.4" height="5" fill="currentColor" stroke="none"/>',
  sparkline: '<path class="a" d="m1.5 11 3-4 3 3 3-6 3 3"/><circle cx="13.5" cy="7" r="1" fill="currentColor"/>',
  stepper: '<circle class="a" cx="3" cy="8" r="1.8" fill="currentColor"/><circle cx="8" cy="8" r="1.8"/><circle cx="13" cy="8" r="1.8"/><path d="M4.8 8h1.4M9.8 8h1.4"/>',
  tabbar: '<rect x="1.5" y="9.5" width="13" height="5" rx="1"/><path d="M5.8 9.5v5M10.2 9.5v5"/><path class="a" d="M2.5 13.5h2.3"/>',
  actioncardlist: '<rect x="1.5" y="1.5" width="13" height="5.5" rx="1"/><rect x="1.5" y="9" width="13" height="5.5" rx="1"/><rect class="a" x="9.5" y="3.5" width="3.5" height="1.5" rx=".5"/><path d="M3.5 3.5h4M3.5 11.5h4"/>',
  autolayout: '<rect x="1.5" y="1.5" width="13" height="13" rx="1"/><rect x="3.5" y="4.5" width="3" height="7"/><rect x="9.5" y="4.5" width="3" height="7"/><path class="a" d="M7 8h2M7.6 7.2 7 8l.6.8M8.4 7.2 9 8l-.6.8"/>',
  bitmapicon: '<rect x="2.5" y="2.5" width="11" height="11" rx="1"/><path d="M3 11.5 6.5 8l2.5 2.5L10.5 9l2.5 2.5"/><rect class="a" x="9.5" y="4" width="2" height="2" fill="currentColor"/>',
  colorpickerbutton: '<rect x="1.5" y="4.5" width="13" height="7" rx="1.5"/><rect class="a" x="3.5" y="6.5" width="5" height="3" fill="currentColor"/><path d="M10.5 7.2 11.5 8.6l1-1.4"/>',
  contentdialog: '<rect x="2.5" y="2.5" width="11" height="11" rx="1.5"/><path d="M4.5 5.5h5M4.5 7.5h7"/><rect class="a" x="8.5" y="10" width="3.5" height="1.8" rx=".5"/>',
  fonticon: '<path d="M4 13 8 3l4 10M5.4 9.5h5.2"/><path class="a" d="M11 3.5h2.5"/>',
  imageicon: '<rect x="3" y="3" width="10" height="10" rx="2"/><path d="m3.5 11 3-3 2 2 1.5-1.5 2.5 2.5"/><circle class="a" cx="10" cy="5.8" r="1" fill="currentColor"/>',
  mediaplayerview: '<rect x="1.5" y="2.5" width="13" height="9" rx="1"/><path class="a" d="M7 5v4l3.2-2z" fill="currentColor"/><path d="M2.5 13.5h11"/><circle cx="6" cy="13.5" r=".9" fill="currentColor"/>',
  navigationbar: '<rect x="1.5" y="2.5" width="13" height="4" rx=".5"/><path class="a" d="M4.5 3.5 3 4.5l1.5 1"/><path d="M6.5 4.5h5M1.5 8.5h13"/>',
  navigationshell: '<rect x="1.5" y="1.5" width="13" height="13" rx="1"/><path d="M5.5 1.5v13"/><path class="a" d="M3 4.5h1M3 7h1M3 9.5h1"/><path d="M7.5 4.5h5"/>',
  pathicon: '<path d="M2.5 12.5C4 6 7 4 9 7s3.5 1.5 4.5-3.5"/><circle class="a" cx="2.5" cy="12.5" r="1" fill="currentColor"/>',
  personpicture: '<circle cx="8" cy="8" r="6.5"/><circle class="a" cx="8" cy="6.5" r="2"/><path d="M4.5 12.5c.8-1.8 2-2.5 3.5-2.5s2.7.7 3.5 2.5"/>',
  progressring: '<circle cx="8" cy="8" r="5.5"/><path class="a" d="M8 2.5a5.5 5.5 0 0 1 5.5 5.5"/>',
  snackbar: '<rect x="1.5" y="9.5" width="13" height="4.5" rx="1"/><path d="M3.5 11.75h5"/><path class="a" d="M10.5 11.75h2"/><path d="M8 3v4M6.5 5.5 8 7l1.5-1.5"/>',
  splitview: '<rect x="1.5" y="2.5" width="13" height="11" rx="1"/><rect class="a" x="2" y="3" width="4" height="10" fill="currentColor" stroke="none" opacity=".35"/><path d="M6 2.5v11"/>',
  symbolicon: '<path class="a" d="m8 2 1.8 3.8 4.2.5-3.1 2.9.8 4.2L8 11.3l-3.7 2.1.8-4.2L2 6.3l4.2-.5z"/>',
  toggleswitch: '<rect x="1.5" y="4.5" width="13" height="7" rx="3.5"/><circle class="a" cx="11" cy="8" r="2" fill="currentColor"/><path d="M4 8h3"/>',
  transitioningcontentcontrol: '<rect x="1.5" y="3.5" width="8" height="9" rx="1"/><rect class="a" x="6.5" y="3.5" width="8" height="9" rx="1"/><path d="M3.5 8h3"/>',
  datacontext: '<ellipse class="a" cx="8" cy="3.5" rx="5.5" ry="2"/><path d="M2.5 3.5v9c0 1.1 2.5 2 5.5 2s5.5-.9 5.5-2v-9M2.5 8c0 1.1 2.5 2 5.5 2s5.5-.9 5.5-2"/>',
};

/** Which icon a type name gets: its own, a family's (definitions, items) or the generic one. */
export function iconKey(typeName: string): string {
  const name = typeName.includes(':') ? 'custom' : typeName.toLowerCase();
  if (ICONS[name]) return name;
  if (name.endsWith('definition')) return 'definition';
  if (name.endsWith('.resources')) return 'resources';
  if (name.endsWith('item')) return name.startsWith('tab') ? 'tabitem' : 'menuitem';
  return 'element';
}

/** An icon's SVG elements (the generic element's for an unknown key). */
export function iconBody(key: string): string {
  return ICONS[key] ?? ICONS.element!;
}

/** An icon as an inline SVG element (aria-hidden: the text beside it names the item). */
export function icon(key: string): SVGSVGElement {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('viewBox', '0 0 16 16');
  svg.setAttribute('width', '16');
  svg.setAttribute('height', '16');
  svg.setAttribute('fill', 'none');
  svg.setAttribute('stroke', 'currentColor');
  svg.setAttribute('stroke-width', '1.1');
  svg.setAttribute('stroke-linecap', 'round');
  svg.setAttribute('stroke-linejoin', 'round');
  svg.setAttribute('aria-hidden', 'true');
  svg.classList.add('icon');
  svg.dataset.icon = ICONS[key] ? key : 'element';
  // Static, trusted markup from the table above.
  svg.innerHTML = iconBody(key);
  return svg;
}

/** Toolbar icons of the panels (Phase 9c): commands rather than element types. */
const TOOL_ICONS: Record<string, string> = {
  categorized: '<path d="M2 3h3M2 8h3M2 13h3"/><path d="M7 3h7M7 8h7M7 13h7"/>',
  bysource: '<rect x="2" y="2.5" width="3" height="3" fill="currentColor"/><rect x="2" y="10.5" width="3" height="3"/><path d="M7 4h7M7 12h7M7 8h5"/>',
  alphabetical: '<path d="M2 7 4 2l2 5M2.7 5.5h2.6M2 9h4l-4 5h4"/><path d="M11.5 2v12M9 11.5l2.5 2.5 2.5-2.5"/>',
  properties: '<path d="M2 4h12M2 8h12M2 12h12"/><circle cx="5" cy="4" r="1.3" fill="currentColor"/><circle cx="10" cy="8" r="1.3" fill="currentColor"/><circle cx="6.5" cy="12" r="1.3" fill="currentColor"/>',
  events: '<path d="M9.5 1.5 3.5 9h4l-1 5.5 6-7.5h-4z"/>',
  names: '<path d="M5.5 3.5h8.5M5.5 8h8.5M5.5 12.5h8.5"/><rect x="1.5" y="2" width="2.5" height="3"/><rect x="1.5" y="6.5" width="2.5" height="3"/><rect x="1.5" y="11" width="2.5" height="3"/>',
  refresh: '<path d="M13 8a5 5 0 1 1-1.5-3.6"/><path d="M11.8 1.8v2.9H8.9"/>',
  datacontext: '<ellipse cx="8" cy="3.5" rx="5.5" ry="2"/><path d="M2.5 3.5v9c0 1.1 2.5 2 5.5 2s5.5-.9 5.5-2v-9M2.5 8c0 1.1 2.5 2 5.5 2s5.5-.9 5.5-2"/>',
  bind: '<path d="M6.5 9.5 9.5 6.5"/><path d="M7 4.5 8.5 3a2.5 2.5 0 0 1 3.5 3.5L10.5 8M9 11.5 7.5 13A2.5 2.5 0 0 1 4 9.5L5.5 8"/>',
  expandall: '<rect x="2" y="2" width="12" height="12" rx="1"/><path d="M5 8h6M8 5v6"/>',
  collapseall: '<rect x="2" y="2" width="12" height="12" rx="1"/><path d="M5 8h6"/>',
  up: '<path d="M8 13.5v-11M4 6.5l4-4 4 4"/>',
  down: '<path d="M8 2.5v11M4 9.5l4 4 4-4"/>',
  promote: '<path d="M13.5 8h-10M7 4.5 3.5 8 7 11.5M1.5 3v10"/>',
  demote: '<path d="M2.5 8h10M9 4.5l3.5 3.5L9 11.5M14.5 3v10"/>',
};

/** A toolbar icon (aria-hidden: the button carries the label). */
export function toolIcon(key: string): SVGSVGElement {
  const svg = icon('element');
  svg.setAttribute('stroke-width', '1.2');
  svg.classList.add('tool-icon');
  svg.dataset.icon = key;
  // Static, trusted markup from the table above.
  svg.innerHTML = TOOL_ICONS[key] ?? ICONS.element!;
  return svg;
}

export const TOOL_ICON_KEYS: readonly string[] = Object.keys(TOOL_ICONS);

export const ICON_KEYS: readonly string[] = Object.keys(ICONS);
