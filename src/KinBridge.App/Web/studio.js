// Preview scope only controls the sample desktop. Apply still publishes one shared theme.
let desktopBackground='', previewScene='desktop', comparing=false
function setDesktopPreview({desktopPreview,desktopColor}){
    desktopBackground=desktopPreview
        ? 'url("data:image/jpeg;base64,'+desktopPreview+'")'
        : /^#[0-9a-f]{6}$/i.test(desktopColor)?'linear-gradient('+desktopColor+','+desktopColor+')':''
    showBackground()
}
function showBackground(){
    const scene=$('scene'), button=$('wallpaper')
    if(!scene||!button)return
    const desktop=previewScene==='desktop'&&!!desktopBackground
    scene.firstElementChild.classList.toggle('night',previewScene==='night')
    if(desktop)scene.style.setProperty('--desktop-preview',desktopBackground)
    else scene.style.removeProperty('--desktop-preview')
    const label=desktop?'Windows desktop':previewScene==='night'?'Dusk':'Valley'
    button.title='Switch preview wallpaper ('+label+')'
    button.setAttribute('aria-label',button.title)
}
function toggleScene(){
    previewScene=previewScene==='night'?(desktopBackground?'valley':'desktop')
        :previewScene==='valley'?'desktop':'night'
    showBackground()
}
const draft=()=>[t,opacity,radius,customAccent,wallpaperEdges,reactiveLight,circadianGlass,colorMatchMode,fenceRadius,cardTabs]
function setDraft(values){
    [t,opacity,radius,customAccent,wallpaperEdges,reactiveLight,circadianGlass,colorMatchMode,fenceRadius,cardTabs]=values
    comparing=false
}
function restoreSaved(){setDraft(saved)}
function syncEditor(){
    if(tab!=='KinStudio'||!$('editing')) return
    const dirty=draft().some((v,i)=>v!==saved[i])
    $('editing').textContent=dirty?'Unsaved changes':'Saved theme'
    $('revert').disabled=!dirty
    $('compare').disabled=!dirty
    for(const range of document.querySelectorAll('.editor input[type=range]')){
        range.style.setProperty('--fill',100*(range.value-range.min)/(range.max-range.min)+'%')
    }
    for(const button of document.querySelectorAll('[data-shape]'))
        button.setAttribute('aria-pressed',Number(button.dataset.shape)===fenceRadius)
}
function chooseAccent(value){
    customAccent=value
    colorMatchMode='custom'
    $('hex').textContent=value.toUpperCase()
    $('themeName').textContent=themeDefs[t].name
    for(const button of document.querySelectorAll('[data-match]'))
        button.setAttribute('aria-pressed',button.dataset.match==='custom')
    for(const button of document.querySelectorAll('.swatch'))
        button.setAttribute('aria-pressed',button.title===themeDefs[t].name)
    updatePreviewStyles()
    drawScene()
}
function chooseSection(i){
    studioSection=i
    if(i===1&&scope!==1)scope=products.length
    render()
}
function changeScope(i){
    scope=i
    if(studioSection===1&&i!==1&&i!==products.length)studioSection=0
    render()
}
function drawScene(){
    const scene=$('scene')
    if(!scene)return
    const values=comparing?saved:draft()
    scene.innerHTML=view(products.map((_,i)=>scope===products.length||i===scope),true,values)
    const hero=scene.firstElementChild
    if(comparing)stylePreview(hero,saved)
    $('compare').setAttribute('aria-pressed',comparing)
    $('compare').lastElementChild.textContent=comparing?'Show draft':'Compare'
    $('previewLabel').textContent=comparing?'Saved theme':'Live preview'
    showBackground()
    hero.onpointermove=e=>{
        const glass=e.target.closest('.glass')
        if(!glass)return
        const r=glass.getBoundingClientRect()
        glass.style.setProperty('--x',(e.clientX-r.left)+'px')
        glass.style.setProperty('--y',(e.clientY-r.top)+'px')
    }
}
function segment(label,active,command,extra=''){
    return `<button aria-pressed="${active}" onclick="${command}" ${extra}>${esc(label)}</button>`
}
function studioLayout(){
    const active=activeThemeView()
    const colour=colorMatchMode==='custom'?customAccent:active.color
    const match=[['custom','Preset'],['windows','Windows'],['wallpaper','Wallpaper']]
    const tabs=['Theme','Fences','Effects']
    const effects=[
        ['Wallpaper reflections','Tint the edges of glass with your wallpaper.',wallpaperEdges,'wallpaperEdges'],
        ['Pointer reactive light','Move the highlight with your pointer.',reactiveLight,'reactiveLight'],
        ['Circadian glass','Shift the warmth of glass throughout the day.',circadianGlass,'circadianGlass']
    ]
    const content=[
        `<div class="control"><b>Colour source</b><div class="segments">
        ${match.map(([mode,name])=>segment(name,colorMatchMode===mode,"colorMatchMode='"+mode+"';render()",'data-match="'+mode+'"')).join('')}</div></div>
        <div class="control"><div class="between"><b>Presets</b><small id="presetName"></small></div><div class="swatches" onpointerleave="$('presetName').textContent=''">
        ${themeDefs.map((d,i)=>`<button aria-label="${d.name}" title="${d.name}" class="swatch" aria-pressed="${colorMatchMode==='custom'&&t===i}" style="--tint:${d.color};--base:${d.surface}" onpointerenter="$('presetName').textContent=this.title" onfocus="$('presetName').textContent=this.title" onblur="$('presetName').textContent=''" onclick="pickTheme(${i})">${ic('tick',15)}</button>`).join('')}
        </div></div>
        <label><b>Accent colour</b><div class="row"><input type="color" aria-label="Custom accent" value="${esc(colour)}" oninput="chooseAccent(this.value)"><code id="hex">${esc(colour.toUpperCase())}</code></div></label>
        ${slider('Glass opacity',opacity,'opacity','%',95)}
        ${slider('KinBar corner radius',radius,'radius','px',30)}`,
        `<div class="control"><b>Fence shape</b><div class="segments">
        ${[['Square',0],['Soft',8],['Rounded',18]].map(([name,r])=>segment(name,fenceRadius===r,'fenceRadius='+r+';render()','data-shape="'+r+'"')).join('')}</div></div>
        ${slider('Fence corner radius',fenceRadius,'fenceRadius','px',30)}
        <div class="control"><b>Fence tabs</b><div class="segments">
        ${segment('Pills',!cardTabs,'cardTabs=false;render()')}${segment('Card Stack',cardTabs,'cardTabs=true;render()')}</div>
        <p>Switch between Launchers and Software in the preview. Individual fences can override these settings in Appearance.</p></div>`,
        effects.map(([name,hint,value,key])=>`<label><div><b>${name}</b><p>${hint}</p></div><input type="checkbox" ${value?'checked':''} onchange="${key}=this.checked;render()"></label>`).join('')
    ][studioSection]
    return `<div class="workbench">
    <section class="stage">
        <div class="between stageTitle"><span class="eyebrow" id="previewLabel">Live preview</span>
        <div class="actions"><button id="compare" onclick="comparing=!comparing;drawScene()" aria-pressed="false">${ic('compare',16)}<span>Compare</span></button>
        <button id="wallpaper" title="Switch preview wallpaper" aria-label="Switch preview wallpaper" onclick="toggleScene()">${ic('picture',17)}</button></div></div>
        <div id="scene"></div>
        <div class="segments scope" role="group" aria-label="Preview apps">
        ${[...products,'All'].map((name,i)=>segment(name,scope===i,'changeScope('+i+')')).join('')}</div>
        <div class="between signature"><div><p class="eyebrow">Theme</p><h2 id="themeName">${esc(active.name)}</h2></div>
        <button id="revert" onclick="restoreSaved();render()">${ic('undo',15)}Revert</button></div>
        <p>Apply to KinBar, KinDeck and KinPulse. Your desktop wallpaper stays the same.</p>
    </section>
    <section class="editor box">
        <div class="studioSections segments" role="group" aria-label="Theme controls">
        ${tabs.map((label,i)=>segment(label,studioSection===i,'chooseSection('+i+')')).join('')}</div>
        <div class="fields">${content}</div>
        <div class="files actions">
        ${btn('Import JSON',"send('importTheme')")}${btn('Export saved',"send('exportTheme')")}
        ${btn('Reset',"setDraft([0,55,18,themeDefs[0].color,true,true,false,'custom',8,false]);render()",'quiet')}</div>
    </section></div>`
}
