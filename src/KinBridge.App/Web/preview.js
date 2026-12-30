const art=[
'<path fill="#ffc542" d="M2 5Q2 3 4 3H10L13 6H29Q31 6 31 9V26Q31 29 28 29H4Q2 29 2 27Z"/><path fill="#fff1c3" d="M4 8H29V21H4Z"/><path fill="#ffba21" d="M2 12H14L17 10H31V26Q31 29 28 29H4Q2 29 2 26Z"/><path fill="#ed8e10" d="M5 25H13V27H5Z"/>',
'<circle fill="#1096de" cx="16" cy="16" r="15"/><path fill="#044da6" d="M3 18Q7 9 19 13Q10 24 29 20Q25 32 12 30Q2 27 3 18"/> <path fill="#2ad2b0" d="M1 16Q6 2 19 13Q24 22 31 16Q32 3 17 1Q4 0 1 16"/>',
'<path fill="#097bc7" d="M2 9L7 6L26 22V31L22 30Z"/><path fill="#22a7f5" d="M2 23L23 1L30 4V28L23 31V10L7 26Z"/>',
'<circle fill="#1ed760" cx="16" cy="16" r="15"/><g stroke="#071b16" stroke-linecap="round" fill="none"><path stroke-width="3" d="M6 11Q17 8 26 13"/><path stroke-width="2.5" d="M7 16Q17 13 24 18"/><path stroke-width="2" d="M9 21Q16 19 22 22"/></g>',
'<rect x="6" y="2" width="22" height="25" rx="3" fill="#1286ed"/><path fill="#54b9ff" d="M5 14H31V27Q31 30 28 30H8Q5 30 5 27Z"/><path fill="#1353be" d="M5 14L18 23L31 14Z"/><rect y="8" width="18" height="18" rx="3" fill="#064ac3"/><ellipse cx="9" cy="17" rx="4" ry="5" stroke="white" stroke-width="2" fill="none"/>',
'<circle fill="#ff214a" cx="16" cy="16" r="15"/><circle cx="16" cy="16" r="10" stroke="white" fill="none"/><path fill="white" d="M13 10L22 16L13 22Z"/>',
'<rect x="1" y="1" width="30" height="30" rx="7" fill="#222b3f"/><path d="M7 9L14 15L7 21M16 22H24" fill="none" stroke="#c8f5ff" stroke-linejoin="round" stroke-width="2.5"/>',
'<rect x="2" y="2" width="28" height="28" rx="7" fill="#8cb2da"/><circle cx="16" cy="16" r="9" stroke="#27456c" stroke-width="5" stroke-dasharray="4 2" fill="#34afff"/><circle cx="16" cy="16" r="6" stroke="white" fill="#2477da"/>'
],names=['File Explorer','Edge','VS Code','Spotify','Outlook','Music','Terminal','Settings'],logo=i=>'<svg viewBox="0 0 32 32" aria-hidden="true">'+art[i]+'</svg>';

const paths={
Home:'M3 10 12 3l9 7v10H15v-7H9v7H3Z',Applications:'M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM14 14h7v7h-7z',
KinStudio:'M12 3l2.5 6.5L21 12l-6.5 2.5L12 21l-2.5-6.5L3 12l6.5-2.5zM19 2v4m-2-2h4',Updates:'M20 10a8 8 0 0 0-14-4L3 9m0-6v6h6M4 14a8 8 0 0 0 14 4l3-3m0 6v-6h-6',
Diagnostics:'M3 12h4l3-7 4 14 3-7h4',
Setup:'M12 3v12m-5-5 5 5 5-5M3 15v5h18v-5',Settings:'M4 6h7m4 0h5M4 12h2m4 0h10M4 18h10m4 0h2M15 6a2 2 0 1 1-4 0 2 2 0 0 1 4 0M10 12a2 2 0 1 1-4 0 2 2 0 0 1 4 0M18 18a2 2 0 1 1-4 0 2 2 0 0 1 4 0',
right:'M5 12h14m-6-6 6 6-6 6',check:'M12 2 3 5v6q0 7 9 11 9-4 9-11V5Z M8 11l3 3 5-5',plus:'M12 4v16M4 12h16',arrow:'M6 18 18 6M7 6h11v11'}
function ic(k,n=19){return '<svg width="'+n+'" height="'+n+'" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.65" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="'+paths[k]+'"/></svg>'}
const mark='<img src="Assets/KinBridge.png" width="39" alt="">'
const products=['KinBar','KinDeck','KinPulse'],desc=['A glass taskbar with movable islands.','Organise desktop icons into fences.','Minimal frosted-glass gaming HUD overlay.'],pics=['Assets/KinBar.ico','Assets/KinDeck.ico','Assets/KinPulse.ico']
const themeDefs=[
{name:'Premium Glass',preset:'PremiumGlass',color:'#78dfff',hue:0,surface:'#0c264d',mode:'glass'},
{name:'Aurora',preset:'PremiumGlass',color:'#78ffcd',hue:-43,surface:'#092b36',mode:'glass'},
{name:'Violet',preset:'PremiumGlass',color:'#c1a1ff',hue:49,surface:'#1d143d',mode:'glass'},
{name:'Frost',preset:'PremiumGlass',color:'#c0d3f2',hue:10,surface:'#132640',mode:'glass'},
{name:'Obsidian',preset:'FrostedObsidian',color:'#60a5fa',hue:0,surface:'#0f1219',mode:'obsidian'},
{name:'Mission Control',preset:'StudioMissionControl',color:'#22d3ee',hue:-12,surface:'#0a0e14',mode:'studio'},
{name:'Adaptive',preset:'AdaptiveGlass',color:'#78dfff',hue:18,surface:'#16243a',mode:'adaptive'},
{name:'Midnight Ember',preset:'MidnightEmber',color:'#ff8a5b',hue:155,surface:'#241114',mode:'ember'},
{name:'Emerald Canopy',preset:'EmeraldCanopy',color:'#34d399',hue:-62,surface:'#0a261f',mode:'emerald'},
{name:'Rose Quartz',preset:'RoseQuartz',color:'#f472b6',hue:95,surface:'#261028',mode:'rose'},
{name:'Solar Daylight',preset:'SolarDaylight',color:'#0284c7',hue:-8,surface:'#eef6ff',mode:'light'},
{name:'Clear Glass',preset:'ClearGlass',color:'#cae7ff',hue:0,surface:'#0f2134',mode:'glass'}
]
const themes=themeDefs.map(d=>d.name),colors=themeDefs.map(d=>d.color)
const $=id=>document.getElementById(id)
function esc(s){return String(s??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]))}
const markStatus=(s,on=true)=>'<span class="tag '+(on?'':'inactive')+'">'+esc(s)+'</span>'
function btn(text,action,cls='',glyph=''){return '<button class="'+cls+'" onclick="'+action+'">'+(glyph?ic(glyph,17):'')+esc(text)+'</button>'}
function msg(text){clearTimeout(timer);$('note').textContent=text;$('note').hidden=false;timer=setTimeout(()=>$('note').hidden=true,2600)}
function go(page){if(tab==='KinStudio'&&page!=='KinStudio')[t,opacity,radius,customAccent,wallpaperEdges,reactiveLight,circadianGlass,colorMatchMode,fenceRadius,cardTabs]=saved;tab=page;trial=false;render();window.scrollTo(0,0)}
function activeThemeView(){
const def=themeDefs[t]||themeDefs[0]
if(colorMatchMode==='windows'&&state){
const light=!!state.windowsLight
return {name:'Match Windows',color:state.windowsAccent||def.color,hue:0,surface:light?'#eef6ff':'#0f1726',mode:light?'light':'glass'}
}
if(colorMatchMode==='wallpaper'&&state){
return {name:'Match wallpaper',color:state.wallpaperAccent||def.color,hue:0,surface:state.wallpaperSurface||def.surface,mode:'glass'}
}
return def
}
function view(flags,studio=false){
const def=activeThemeView()
const cls=[def.mode==='light'?'preview-light':'',def.mode==='studio'?'preview-mono':'',circadianGlass?'preview-circadian':''].filter(Boolean).join(' ')
let fence=(name,ids)=>{
if(studio&&name==='Workspace'){
    let tabs=['Launchers','Software'].map((n,i)=>btn(n,'previewTab='+i+';render()',previewTab===i?'front':'')).join('')
    return '<div class="fence glass sample '+(cardTabs?'cards':'')+'"><b>Gaming<i>...</i></b><div class="sampleTabs">'+tabs+'</div><div class="icons">'+(previewTab?[1,3,4]:ids).map(logo).join('')+'</div></div>'
}
return '<div class="fence glass"><b>'+name+'<i>···</i></b><div class="icons">'+ids.map(logo).join('')+'</div></div>'}
let rail='<div class="rail"><div class="glass"><i class="windows"></i>'+[0,1,2,4].map(logo).join('')+'</div><div class="glass">'+logo(3)+'<div class="pulse">'+[20,50,75,45,100,75,35,65,20].map((h,i)=>'<i style="height:'+h+'%;animation-delay:-'+i*.23+'s"></i>').join('')+'</div>Ⅱ</div><div class="glass">10:24</div></div>'
let hud='<div class="hud-pill glass"><span>CPU <b>18%</b> · 58°</span><i></i><span>GPU <b>42%</b> · 61°</span><i></i><span>21:40</span></div>'
return '<div class="hero '+(studio?'studio ':'')+cls+'">'+(studio?'':'<div><div class="big">Your desktop.<br><span>Connected.</span></div><p>'+esc(def.name)+' · Desktop preview</p>'+btn('Open KinStudio',"go(\'KinStudio\')",'','KinStudio')+'</div>')+'<div class="desktop" aria-label="Desktop preview">'+(flags[2]?hud:'')+(flags[1]?'<div class="fences">'+fence('Workspace',[0,2,6])+fence('Personal',[1,3,4])+'</div>':'')+(flags[0]?rail:'')+'</div></div>'}
function updatePreviewStyles(){const def=activeThemeView();const accent=colorMatchMode==='custom'?(customAccent||def.color):def.color;let s=document.body.style;s.setProperty('--a',accent);s.setProperty('--hue',def.hue+'deg');s.setProperty('--glass',opacity+'%');s.setProperty('--fence-radius',fenceRadius+'px');s.setProperty('--radius',radius+'px');s.setProperty('--surface',def.surface)}
function slider(name,val,key,unit,max){return '<label>'+esc(name)+'<div class="row"><input type="range" aria-label="'+esc(name)+'" min="'+(key==='opacity'?4:0)+'" max="'+max+'" value="'+val+'" oninput="'+key+'=+this.value;this.nextSibling.textContent=this.value+\''+unit+'\';updatePreviewStyles()"><b style="width:45px">'+val+unit+'</b></div></label>'}

