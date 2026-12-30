let state, pending, timer, scope=2, tab='Home', trial=false
let picked=[true,true]
let startWithWindows=true
let saved=[0,55,18,'#78dfff',true,true,false,'custom']
let [t,opacity,radius,customAccent,wallpaperEdges,reactiveLight,circadianGlass,colorMatchMode]=saved

function resolveThemeIndex(preset,accent){
    const hex=(accent||'').toLowerCase()
    const p=preset||'PremiumGlass'
    const exact=themeDefs.findIndex(d=>d.preset.toLowerCase()===p.toLowerCase()&&d.color.toLowerCase()===hex)
    if(exact>=0) return exact
    const byPreset=themeDefs.findIndex(d=>d.preset.toLowerCase()===p.toLowerCase())
    if(byPreset>=0) return byPreset
    const byColor=themeDefs.findIndex(d=>d.color.toLowerCase()===hex)
    return byColor>=0?byColor:0
}

function pickTheme(i){
    t=i
    colorMatchMode='custom'
    customAccent=themeDefs[i].color
    render()
}

function send(action,data={}) {
    if(pending) return
    pending=action
    document.body.classList.add('busy')
    if(action==='install') msg('Installing selected applications…')
    chrome.webview.postMessage({action,...data})
}

chrome.webview.addEventListener('message',({data})=>{
    if(data.error) return msg(data.error)
    if(data.complete){
        if(pending==='install' && data.result.startsWith('Installation complete')) go('Applications')
        pending=null
        document.body.classList.remove('busy')
        if(data.result) msg(data.result)
        return
    }
    if(!state && !data.apps.some(a=>a.installed||a.running)) tab='Setup'
    state=data
    const idx=resolveThemeIndex(data.preset,data.accent)
    saved=[idx,data.opacity??55,data.radius??18,data.accent||themeDefs[idx].color,data.wallpaperEdges!==false,data.reactiveLight!==false,!!data.circadianGlass,data.colorMatchMode||'custom']
    if(tab!=='KinStudio'||pending==='theme'||pending==='importTheme') [t,opacity,radius,customAccent,wallpaperEdges,reactiveLight,circadianGlass,colorMatchMode]=saved
    render()
})
function setup(i){
    picked=state.apps.map((a,j)=>!!a.package && !a.running && !a.installed && (i==null||i===j))
    go('Setup')
}
function studio(i=2){scope=i;go('KinStudio')}
function pick(i){picked[i]=!picked[i];render()}
function command(label,action,i,cls=''){
    return btn(label,"send('"+action+"',{index:"+i+"})",cls)
}
function cards(choose=false){
    return '<div class="cards">'+state.apps.map((a,i)=>{
        const status=a.running?'Running':a.installed?'Installed':'Not installed'
        const version=String(a.version||'').replace(/[^0-9.]/g,'')
        const canPick=choose && !a.installed && !a.running && a.package
        if(choose&&!canPick) picked[i]=false
        let buttons=''
        if(a.running) buttons+=command('Stop','stop',i)
        else if(a.installed) buttons+=command('Launch','launch',i,'primary')
        else if(a.package) buttons+=btn('Install','setup('+i+')','primary','Setup')
        if(a.installed||a.running) buttons+=btn('Customise','studio('+i+')','','Settings')
        if((tab==='Applications'||tab==='Home')&&a.installed) buttons+=command('Uninstall','remove',i,'danger')
        return `<section class="box product ${canPick?'choose':''} ${canPick&&picked[i]?'selected':''}" ${canPick?'onclick="pick('+i+')"':''}>
          <div class="between"><div class="row"><img src="${pics[i]}" alt=""><div><h3>${esc(a.name)}</h3>
          <small>${version?'v'+esc(version):'Package unavailable'}</small></div></div>
          ${canPick?'<input type="checkbox" aria-label="'+esc(a.name)+'" '+(picked[i]?'checked':'')+'>':markStatus(status,a.running)}</div>
          <p>${esc(desc[i])}</p>${choose?'':'<div class="actions">'+buttons+'</div>'}</section>`
    }).join('')+'</div>'
}

function render(){
style()
let nav=k=>'<button title="'+k+'" aria-label="'+k+'" class="'+(tab===k?'active':'')+'" onclick="'+(k==='Setup'?'setup()':k==='KinStudio'?'studio()':"go('"+k+"')")+'">'+(k==='KinStudio'?'<img width="20" src="Assets/KinStudio.png" alt="">':ic(k))+'<span>'+(k==='Setup'?'Setup guide':k)+'</span></button>'
$('side').innerHTML='<div class="brand">'+mark+'<span>KinBridge</span></div>'+['Home','Applications','KinStudio','Updates'].map(nav).join('')+'<hr>'+nav('Setup')+'<div class="spacer"></div>'+nav('Settings')+'<div class="foot"><div><b>CoreKin</b><br><small>KinBridge v'+esc(state.version)+'</small></div></div>'

const apps=state.apps
const updates=apps.some(a=>a.update)
const status=state.updateStatus||'Not checked'
const actionLabel=state.checking?'Checking…':'Check for updates'
const banner='<div class="box between banner"><div class="row">'+ic('check',27)+'<div><b>'+
    esc(status)+'</b><p>Last checked: '+esc(state.lastCheck)+(updates?' · Local app updates available':'')+'</p></div></div>'+
    (state.staged?btn('Cancel update',"send('cancelUpdate')"):
      state.release&&state.installedManager&&!state.checking?btn('Download update',"send('download')",'primary','Setup'):
      btn(actionLabel,"send('check')",'','Updates'))+'</div>'
const pref='<label><div><b>Check for updates automatically</b><p>Check at launch and every 12 hours while KinBridge is open.</p></div><input type="checkbox" '+(state.auto?'checked':'')+' onchange="send(\'auto\',{enabled:this.checked})"></label>'+
    (state.installedManager?'<label><div><b>Install verified updates automatically</b><p>Update KinBridge when it closes. Update managed apps from the bundle when they are stopped. Requires a trusted signed release.</p></div><input type="checkbox" '+(state.installAutomatically?'checked':'')+' onchange="send(\'autoInstall\',{enabled:this.checked})"></label>':
    '<p>Portable copies can check versions. Install KinBridge to enable automatic installation.</p>')
let heading=tab, action='', page=''
if(tab==='Home'){
    heading='Overview'
    action=btn('Add apps','setup()','','plus')
    page=view(apps.map(a=>a.installed||a.running))+'<div class="sub between"><h2>My applications</h2>'+btn('Manage apps',"go('Applications')",'quiet','right')+'</div>'+cards()+banner
}
if(tab==='Applications'){
    action=btn('Setup guide','setup()','primary','Setup')
    page=cards()+'<div class="sub"><h2>Desktop preview</h2></div>'+view(apps.map(a=>a.installed||a.running),true)
}
if(tab==='Setup'){
    heading=trial?'Desktop preview':'Choose your apps'
    action=btn('Skip to dashboard',"go('Home')",'quiet','right')
    const options=cards(true)
    if(trial){
        page=view(apps.map((a,i)=>a.installed||a.running||picked[i]),true)+
            '<div class="sub between"><p>Preview only. No applications have been installed.</p>'+
            btn('Back to setup','trial=false;render()')+'</div>'
    }else{
    page=view(apps.map((a,i)=>a.installed||a.running||picked[i]),true)+
        '<div class="sub"><h2>What would you like to install?</h2><p>Each selected app gets its own Start shortcut and entry in Windows Installed apps. KinStudio is included.</p></div>'+
        options+'<div class="box sub"><label><div><b>Start installed apps with Windows</b><p>Automatically open your selected apps when you sign in. You can change this anytime in Settings.</p></div><input type="checkbox" '+(startWithWindows?'checked':'')+' onchange="startWithWindows=this.checked"></label></div>'+
        '<div class="actions end">'+btn('Try before installing','trial=!trial;render()')+
        btn('Install selected',"send('install',{selection:picked,startWithWindows})",'primary','Setup')+'</div>'
}
}
if(tab==='KinStudio'){
    const def=themeDefs[t]||themeDefs[0]
    const shown=activeThemeView()
    const shownAccent=colorMatchMode==='custom'?(customAccent||def.color):shown.color
    const subtitle=colorMatchMode==='windows'?'Matching Windows colour theme':colorMatchMode==='wallpaper'?'Matching desktop wallpaper':def.preset
    action=btn('Apply theme',"send('theme',{theme:t,preset:'"+def.preset+"',accent:customAccent,opacity,radius,wallpaperEdges,reactiveLight,circadianGlass,colorMatchMode})",'primary')
    page=view(products.map((_,i)=>scope===2||i===scope),true)+
        '<div class="sub between"><div><h2>'+esc(shown.name)+'</h2><small>'+esc(subtitle)+' · '+esc(shownAccent.toUpperCase())+'</small></div><div class="actions">'+[...products,'Both'].map((n,i)=>btn(n,'scope='+i+';render()',scope===i?'selected':'')).join('')+'</div></div>'+
        '<div class="stack box">'+
        '<label><div><b>Colour match</b><p>Follow your Windows accent theme or desktop wallpaper live.</p></div><div class="actions">'+[['custom','Preset'],['windows','Windows theme'],['wallpaper','Desktop wallpaper']].map(([m,l])=>btn(l,"colorMatchMode='"+m+"';render()",colorMatchMode===m?'selected':'')).join('')+'</div></label>'+
        '<label><div><b>Theme presets</b><p>Curated looks shared across KinBar and KinDeck.</p></div><div class="swatches">'+themeDefs.map((d,i)=>'<button title="'+esc(d.name)+'" aria-label="'+esc(d.name)+'" class="swatch '+(colorMatchMode==='custom'&&t===i?'chosen':'')+'" style="background:linear-gradient(135deg,'+d.color+','+d.surface+')" onclick="pickTheme('+i+')"></button>').join('')+'</div></label>'+
        '<label><div><b>Custom accent</b><p>Override the preset highlight colour.</p></div><div class="row"><input type="color" aria-label="Custom accent" value="'+esc(shownAccent)+'" oninput="colorMatchMode=\'custom\';customAccent=this.value;this.nextSibling.textContent=this.value.toUpperCase();style()"><code class="hex">'+esc(shownAccent.toUpperCase())+'</code></div></label>'+
        slider('Glass opacity',opacity,'opacity','%',95)+
        slider('Corner radius',radius,'radius','px',30)+
        '<label><div><b>Wallpaper reflections</b><p>Tint glass edges using your cached desktop wallpaper.</p></div><input type="checkbox" '+(wallpaperEdges?'checked':'')+' onchange="wallpaperEdges=this.checked;render()"></label>'+
        '<label><div><b>Pointer reactive light</b><p>Subtle specular highlight following the cursor.</p></div><input type="checkbox" '+(reactiveLight?'checked':'')+' onchange="reactiveLight=this.checked;render()"></label>'+
        '<label><div><b>Circadian glass</b><p>Gently shift warmth across morning, day, dusk, and midnight.</p></div><input type="checkbox" '+(circadianGlass?'checked':'')+' onchange="circadianGlass=this.checked;render()"></label>'+
        '</div><div class="between sub"><div class="actions">'+btn('Export JSON',"send('exportTheme')")+btn('Import JSON',"send('importTheme')")+'</div>'+btn('Reset',"t=0;colorMatchMode='custom';customAccent=themeDefs[0].color;opacity=55;radius=18;wallpaperEdges=true;reactiveLight=true;circadianGlass=false;render()")+'</div>'
}
if(tab==='Updates'){
    const appRows=apps.map((a,i)=>{
        const channel=a.running?'Running':a.managed?'Managed':a.installed?'Standalone':'Not installed'
        const localTxt=a.package?'Bundled v'+esc(a.package):'No bundle'
        const onlineTxt=a.onlineVersion?(a.onlineUpdate?'v'+esc(a.onlineVersion)+' available'+(a.onlineFromSuite?' (suite)':''):'Up to date (v'+esc(a.onlineVersion)+')'):'Online not checked'
        let act=btn('Check',"send('checkApp',{index:"+i+"})")
        if(a.update&&a.managed&&!a.running) act+=btn('Update',"send('install',{selection:["+(i===0)+","+(i===1)+"]})",'primary')
        else if(a.canDownloadOnline&&!a.running) act+=btn('Download update',"send('downloadApp',{index:"+i+"})",'primary')
        else if(a.onlineUpdate&&a.managed) act+='<small>Update KinBridge</small>'
        else if((a.update||a.onlineUpdate)&&a.running) act+='<small>Stop to update</small>'
        return '<div class="between update-row"><div><b>'+esc(a.name)+'</b> <small>· '+esc(channel)+'</small><p>'+localTxt+' · '+onlineTxt+'</p></div><div class="actions">'+act+'</div></div>'
    }).join('')
    const healthRows=apps.map(a=>{
        const detail=a.running?('PID '+esc(a.pid??'?')+' · v'+esc(a.version??'?')+(a.pingMs!=null?(a.pingOk?' · '+a.pingMs+' ms':' · ping failed'):'')):'Not running'
        return '<div class="between"><div><b>'+esc(a.name)+'</b><p>'+detail+'</p></div>'+markStatus(a.running?'Connected':'Offline',a.running)+'</div>'
    }).join('')
    const pipeNote=state.pipeError?'<p class="warn">Last pipe error: '+esc(state.pipeError)+'</p>':''
    page=banner+
        '<div class="sub"><h2>Applications</h2><p>Check individual apps for updates or update managed copies from the KinBridge bundle.</p></div>'+
        '<div class="box stack">'+appRows+'</div>'+
        '<div class="sub between"><h2>Live suite health</h2>'+btn('Ping apps',"send('pingSuite')")+'</div>'+
        '<div class="box stack">'+healthRows+pipeNote+'<small>Last ping: '+esc(state.lastPing||'Not pinged')+'</small></div>'+
        '<br><div class="box">'+pref+'</div>'
}
if(tab==='Settings'){
    const appStartupRows=apps.map((a,i)=>{
        const hint=a.installed?'Automatically open '+a.name+' when you sign in.':'Install '+a.name+' first to enable automatic startup.'
        return '<label><div><b>Start '+esc(a.name)+' with Windows</b><p>'+esc(hint)+'</p></div><input type="checkbox" '+(a.startup?'checked':'')+' '+(a.installed?'':'disabled')+' onchange="send(\'appStartup\',{index:'+i+',enabled:this.checked})"></label>'
    }).join('')
    page='<div class="stack box">'+pref+
        '<label><div><b>Start KinBridge with Windows</b><p>Open KinBridge when you sign in.</p></div><input type="checkbox" '+(state.launch?'checked':'')+' onchange="send(\'startup\',{enabled:this.checked})"></label>'+
        appStartupRows+'</div>'
}
$('main').innerHTML='<header class="between"><h1>'+esc(heading)+'</h1>'+action+'</header>'+page
if(tab==='Setup'&&!trial) document.querySelector('.end .primary').disabled=!picked.some(Boolean)
}
send('ready')
