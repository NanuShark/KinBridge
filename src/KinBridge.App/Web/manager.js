let state, pending, timer, scope=3, tab='Home', trial=false
let picked=[true,true,true]
let startWithWindows=true
let studioSection=0,previewTab=0
let saved=[0,55,18,'#78dfff',true,true,false,'custom',8,false]
let [t,opacity,radius,customAccent,wallpaperEdges,reactiveLight,circadianGlass,colorMatchMode,fenceRadius,cardTabs]=saved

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
    if(themeDefs[i].preset==='ClearGlass'){
        opacity=22
        radius=24
        fenceRadius=18
        cardTabs=true
    }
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
    if(data.navigate){go(data.navigate);return}
    if(data.progress){
        state.transfer=data.progress
        const el=$('transfer')
        if(el) el.innerHTML=downloadDetails(data.progress)
        return
    }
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
    saved=[idx,data.opacity??55,data.radius??18,data.accent||themeDefs[idx].color,data.wallpaperEdges!==false,data.reactiveLight!==false,!!data.circadianGlass,data.colorMatchMode||'custom',data.fenceRadius??8,!!data.cardTabs]
    if(tab!=='KinStudio'||pending==='theme'||pending==='importTheme') [t,opacity,radius,customAccent,wallpaperEdges,reactiveLight,circadianGlass,colorMatchMode,fenceRadius,cardTabs]=saved
    render()
})
function setup(i){
    picked=state.apps.map((a,j)=>!!a.package && !a.running && !a.installed && (i==null||i===j))
    go('Setup')
}
function studio(i=3){scope=i;go('KinStudio')}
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

function formatEta(seconds){
    if(!isFinite(seconds)||seconds<=0) return ''
    if(seconds<60) return Math.ceil(seconds)+'s left'
    if(seconds<3600) return Math.floor(seconds/60)+'m '+Math.floor(seconds%60)+'s left'
    return Math.floor(seconds/3600)+'h '+Math.floor((seconds%3600)/60)+'m left'
}

function downloadDetails(t){
    if(!t) return ''
    const pct=t.bytes===t.total?100:Math.floor(100*t.bytes/t.total)
    const mb=n=>(n/1e6).toFixed(2)+' MB'
    const speed=t.speed>=1e6?mb(t.speed):Math.round(t.speed/1000)+' KB'
    const eta=(t.speed>0&&t.bytes<t.total)?formatEta((t.total-t.bytes)/t.speed):''
    return '<progress aria-label="Download progress" style="width:100%" max="'+t.total+'" value="'+t.bytes+'"></progress>'+
        '<p>'+pct+'% &middot; '+mb(t.bytes)+' of '+mb(t.total)+' &middot; '+speed+'/s'+(eta?' &middot; '+eta:'')+'</p>'
}

function renderNotes(title,notes){
    if(!notes) return ''
    const lines=esc(notes).split(/\r?\n/)
    let html='',inList=false
    for(const raw of lines){
        const line=raw.trim()
        if(!line){if(inList){html+='</ul>';inList=false}continue}
        if(/^#{1,3}\s+/.test(line)){
            if(inList){html+='</ul>';inList=false}
            html+='<strong>'+line.replace(/^#{1,3}\s+/,'')+'</strong>'
        }else if(/^[-*•]\s+/.test(line)){
            if(!inList){html+='<ul>';inList=true}
            html+='<li>'+line.replace(/^[-*•]\s+/,'')+'</li>'
        }else{
            if(inList){html+='</ul>';inList=false}
            html+='<p>'+line+'</p>'
        }
    }
    if(inList) html+='</ul>'
    return '<details class="notes"><summary>'+esc(title)+'</summary><div class="notes-body">'+html+'</div></details>'
}

function render(){
updatePreviewStyles()
let nav=k=>'<button title="'+k+'" aria-label="'+k+'" class="'+(tab===k?'active':'')+'" onclick="'+(k==='Setup'?'setup()':k==='KinStudio'?'studio()':"go('"+k+"')")+'">'+(k==='KinStudio'?'<img width="20" src="Assets/KinStudio.png" alt="">':ic(k))+'<span>'+(k==='Setup'?'Setup guide':k)+'</span></button>'
$('side').innerHTML='<div class="brand">'+mark+'<span>KinBridge</span></div>'+['Home','Applications','KinStudio','Updates','Diagnostics'].map(nav).join('')+'<hr>'+nav('Setup')+'<div class="spacer"></div>'+nav('Settings')+'<div class="foot"><div><b>CoreKin</b><br><small>KinBridge v'+esc(state.version)+'</small></div></div>'

const apps=state.apps
const appUpdates=apps.filter(a=>a.installed&&(a.update||a.canDownloadOnline))
const managerUpdate=!!(state.release&&state.installedManager)
const totalUpdates=appUpdates.length+(managerUpdate?1:0)
const status=state.updateStatus||'Not checked'
const actionLabel=state.checking?'Checking…':'Check all apps'
let bannerAction=''
if(state.checking) bannerAction=''
else if(state.staged) bannerAction='<div class="actions">'+btn('Install and restart KinBridge',"send('restart')",'primary')+btn('Cancel update',"send('cancelUpdate')")+'</div>'
else if(totalUpdates>=2) bannerAction='<div class="actions">'+btn('Update all ('+totalUpdates+')',"send('updateAll')",'primary','Setup')+btn(actionLabel,"send('check')",'','Updates')+'</div>'
else if(managerUpdate) bannerAction='<div class="actions">'+btn('Update KinBridge',"send('download')",'primary','Setup')+btn(actionLabel,"send('check')",'','Updates')+'</div>'
else if(appUpdates.length===1) bannerAction='<div class="actions">'+btn('Update '+appUpdates[0].name,"send('updateAll')",'primary','Setup')+btn(actionLabel,"send('check')",'','Updates')+'</div>'
else bannerAction=btn(actionLabel,"send('check')",'','Updates')
const managerNotes=(state.release&&state.releaseNotes)?renderNotes('Release notes · '+state.release,state.releaseNotes):''
const banner='<div class="box banner"><div class="between"><div class="row">'+ic('check',27)+'<div><b>'+
    esc(status)+'</b><div id="transfer">'+downloadDetails(state.transfer)+'</div><p>Last checked: '+esc(state.lastCheck)+(appUpdates.length?' · '+appUpdates.length+' app update(s) ready':'')+'</p></div></div>'+
    bannerAction+'</div>'+managerNotes+'</div>'
const pref='<label><div><b>Check for updates automatically</b><p>Check at launch and every 12 hours while KinBridge is open.</p></div><input type="checkbox" '+(state.auto?'checked':'')+' onchange="send(\'auto\',{enabled:this.checked})"></label>'+
    (state.installedManager?'<label><div><b>Install verified updates automatically</b><p>Update KinBridge when it closes, and update stopped apps automatically when verified updates are found.</p></div><input type="checkbox" '+(state.installAutomatically?'checked':'')+' onchange="send(\'autoInstall\',{enabled:this.checked})"></label>':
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
    action=btn('Apply to all',"send('theme',{theme:t,preset:'"+def.preset+"',accent:customAccent,opacity,radius,wallpaperEdges,reactiveLight,circadianGlass,colorMatchMode,fenceRadius,cardTabs})",'primary')
    page=view(products.map((_,i)=>scope===products.length||i===scope),true)+
        '<div class="sub between"><div><h2>'+esc(shown.name)+'</h2><small>'+esc(subtitle)+' · '+esc(shownAccent.toUpperCase())+'</small></div><div class="actions"><small>Preview</small>'+[...products,'All'].map((n,i)=>btn(n,'scope='+i+';render()',scope===i?'selected':'')).join('')+'</div></div>'+
        '<div class="actions studioSections">'+['Theme','Fences','Effects'].map((label,i)=>btn(label,'studioSection='+i+';if(studioSection===1&&scope!==1)scope=products.length;render()',studioSection===i?'selected':'')).join('')+'</div>'+
        '<div class="stack box">'+
        (studioSection===0?
        '<label><div><b>Colour match</b><p>Follow your Windows accent theme or desktop wallpaper live.</p></div><div class="actions">'+[['custom','Preset'],['windows','Windows theme'],['wallpaper','Desktop wallpaper']].map(([m,l])=>btn(l,"colorMatchMode='"+m+"';render()",colorMatchMode===m?'selected':'')).join('')+'</div></label>'+
        '<label><div><b>Theme presets</b><p>Shared across KinBar, KinDeck and KinPulse.</p></div><div class="swatches">'+themeDefs.map((d,i)=>'<button title="'+esc(d.name)+'" aria-label="'+esc(d.name)+'" class="swatch '+(colorMatchMode==='custom'&&t===i?'chosen':'')+'" style="background:linear-gradient(135deg,'+d.color+','+d.surface+')" onclick="pickTheme('+i+')">'+esc(d.name)+'</button>').join('')+'</div></label>'+
        '<label><div><b>Custom accent</b><p>Override the preset highlight colour.</p></div><div class="row"><input type="color" aria-label="Custom accent" value="'+esc(shownAccent)+'" oninput="colorMatchMode=\'custom\';customAccent=this.value;this.nextSibling.textContent=this.value.toUpperCase();updatePreviewStyles()"><code class="hex">'+esc(shownAccent.toUpperCase())+'</code></div></label>'+
        slider('Glass opacity',opacity,'opacity','%',95)+
        slider('KinBar corner radius',radius,'radius','px',30)
        :studioSection===1?
        '<label><b>Fence shape</b><div class="actions">'+[['Square',0],['Soft',8],['Rounded',18]].map(([name,r])=>btn(name,'fenceRadius='+r+';render()',fenceRadius===r?'selected':'')).join('')+'</div></label>'+
        slider('Fence corner radius',fenceRadius,'fenceRadius','px',30)+
        '<label><div><b>Tabs</b><p>For fences with two or more tabs.</p></div><div class="actions">'+btn('Pills','cardTabs=false;render()',!cardTabs?'selected':'')+btn('Card Stack','cardTabs=true;render()',cardTabs?'selected':'')+'</div></label>'+
        '<p>Use Appearance in a fence menu to override its shape or tabs.</p>'
        :
        '<label><div><b>Wallpaper reflections</b><p>Tint glass edges using your cached desktop wallpaper.</p></div><input type="checkbox" '+(wallpaperEdges?'checked':'')+' onchange="wallpaperEdges=this.checked;render()"></label>'+
        '<label><div><b>Pointer reactive light</b><p>Subtle specular highlight following the cursor.</p></div><input type="checkbox" '+(reactiveLight?'checked':'')+' onchange="reactiveLight=this.checked;render()"></label>'+
        '<label><div><b>Circadian glass</b><p>Gently shift warmth across morning, day, dusk, and midnight.</p></div><input type="checkbox" '+(circadianGlass?'checked':'')+' onchange="circadianGlass=this.checked;render()"></label>')+
        '</div><div class="between sub"><div class="actions">'+btn('Export JSON',"send('exportTheme')")+btn('Import JSON',"send('importTheme')")+'</div>'+btn('Reset',"t=0;colorMatchMode='custom';customAccent=themeDefs[0].color;opacity=55;radius=18;fenceRadius=8;cardTabs=false;wallpaperEdges=true;reactiveLight=true;circadianGlass=false;render()")+'</div>'
}
if(tab==='Updates'){
    const appRows=apps.map((a,i)=>{
        const channel=a.running?'Running':a.installed?'Installed':'Not installed'
        const localTxt=a.package?'Bundled v'+esc(a.package):'No bundle'
        const onlineTxt=a.onlineVersion?(a.onlineUpdate?'v'+esc(a.onlineVersion)+' available'+(a.onlineFromSuite?' (suite)':''):'Up to date (v'+esc(a.onlineVersion)+')'):'Online not checked'
        let act=btn('Check',"send('checkApp',{index:"+i+"})")
        if(state.checking) act=''
        else if(a.update&&!a.preferOnline) act+=command('Update','bundle',i,'primary')
        else if(a.canDownloadOnline) act+=command('Update','downloadApp',i,'primary')
        const appNotes=(a.onlineUpdate&&a.onlineNotes)?renderNotes('Release notes · '+(a.onlineTag||'v'+a.onlineVersion),a.onlineNotes):''
        return '<div class="update-row"><div class="between"><div><b>'+esc(a.name)+'</b> <small>· '+esc(channel)+'</small><p>'+localTxt+' · '+onlineTxt+'</p></div><div class="actions">'+act+'</div></div>'+appNotes+'</div>'
    }).join('')
    const healthRows=apps.map(a=>{
        const detail=a.running?('PID '+esc(a.pid??'?')+' · v'+esc(a.version??'?')+(a.pingMs!=null?(a.pingOk?' · '+a.pingMs+' ms':' · ping failed'):'')):'Not running'
        return '<div class="between"><div><b>'+esc(a.name)+'</b><p>'+detail+'</p></div>'+markStatus(a.running?'Connected':'Offline',a.running)+'</div>'
    }).join('')
    const pipeNote=state.pipeError?'<p class="warn">Last pipe error: '+esc(state.pipeError)+'</p>':''
    page=banner+
        '<div class="sub"><h2>Applications</h2><p>Check each app separately. KinBridge closes and reopens running apps during updates.</p></div>'+
        '<div class="box stack">'+appRows+'</div>'+
        '<div class="sub between"><h2>Live suite health</h2>'+btn('Ping apps',"send('pingSuite')")+'</div>'+
        '<div class="box stack">'+healthRows+pipeNote+'<small>Last ping: '+esc(state.lastPing||'Not pinged')+'</small></div>'+
        '<br><div class="box">'+pref+'</div>'
}
if(tab==='Diagnostics'){
    const d=state.diagnostics||{}
    const tb=d.taskbar||{}
    const partials=d.partialDownloads||[]
    const logs=d.recentKinBarLogs||[]
    action='<div class="actions">'+btn('Refresh &amp; ping',"send('diagnostics')",'','Updates')+btn('Copy report',"send('copyDiagnostics')",'primary')+btn('Open CoreKin folder',"send('openDataFolder')")+'</div>'
    const kv=(k,v,cls='')=>'<div class="diag-kv"><span>'+esc(k)+'</span><b class="'+cls+'">'+esc(v)+'</b></div>'
    const peerRows=apps.map(a=>{
        const detail=a.running?('PID '+esc(a.pid??'?')+' · v'+esc(a.version??'?')+' · '+esc(a.pipe||'')+(a.pingMs!=null?(a.pingOk?' · '+a.pingMs+' ms':' · ping failed'):'')):'Offline'
        return kv(a.name,detail,a.running?'':'inactive')
    }).join('')
    const partialRows=partials.length?partials.map(p=>kv(p.fileName,(p.bytes/1e6).toFixed(2)+' MB')).join(''):kv('Resumable partials','None')
    const logText=logs.length?esc(logs.join('\n')):'No recent KinBar log entries.'
    page='<div class="diag-grid">'+
        '<section class="box stack"><h2>Named pipes &amp; live IPC</h2>'+
        kv('KinBridge pipe',d.selfPipeName||'—')+
        kv('Listener',d.selfPipeListening?'Listening':'Stopped',d.selfPipeListening?'':'warn')+
        kv('Active peers',String(d.activePeerCount??0))+
        kv('Last ping',d.lastPing||'Not pinged')+
        (d.lastPipeError?kv('Last pipe error',d.lastPipeError,'warn'):'')+
        peerRows+'</section>'+
        '<section class="box stack"><h2>Windows taskbar &amp; Guardian</h2>'+
        kv('Status',tb.summary||'Unknown',tb.needsAttention?'warn':'')+
        kv('Taskbar windows',(tb.visibleTaskbars??0)+' visible · '+(tb.hiddenTaskbars??0)+' hidden')+
        kv('KinBar Guardian',tb.guardianActive?'Active':'Inactive')+
        kv('Recovery marker',tb.markedHidden?'Set':'Clear',tb.markedHidden&&!tb.guardianActive?'warn':'')+
        '<div class="actions">'+btn('Restore Windows taskbar',"send('restoreTaskbar')",tb.needsAttention?'primary':'')+'</div></section>'+
        '<section class="box stack"><h2>Updater &amp; downloads</h2>'+
        kv('Install mode',d.installedManager?'Installed':'Portable')+
        kv('Trust mode',d.trustMode||'—')+
        kv('Auto-check / install',(d.autoCheck?'On':'Off')+' / '+(d.autoInstall?'On':'Off'))+
        kv('Last check',d.lastCheck||'Not checked')+
        kv('Status',d.updateStatus||'—')+
        kv('Staged update',d.hasStagedUpdate?'Ready to install':'None')+
        partialRows+'</section>'+
        '<section class="box stack"><h2>Environment &amp; recent KinBar log</h2>'+
        kv('KinBridge version','v'+(d.version||state.version||'—'))+
        kv('OS',d.osVersion||'—')+
        kv('Process RAM',(d.workingSetMb!=null?d.workingSetMb.toFixed(1)+' MB':'—'))+
        kv('Data folder',d.dataDirectory||'—')+
        '<pre class="diag-log">'+logText+'</pre></section>'+
        '</div>'
}
if(tab==='Settings'){
    const order=['1st (0s)','2nd (+2.2s)','3rd (+4.4s)']
    const appStartupRows=apps.map((a,i)=>{
        const hint=!a.installed
            ?'Install '+a.name+' first to enable automatic startup.'
            :state.coordinatedStartup
                ?'Staggered startup · launches '+(order[i]||'after previous apps')+' via KinBridge.'
                :'Automatically open '+a.name+' when you sign in.'
        return '<label><div><b>Start '+esc(a.name)+' with Windows</b><p>'+esc(hint)+'</p></div><input type="checkbox" '+(a.startup?'checked':'')+' '+(a.installed?'':'disabled')+' onchange="send(\'appStartup\',{index:'+i+',enabled:this.checked})"></label>'
    }).join('')
    page='<div class="stack box">'+pref+
        '<label><div><b>Close to system tray</b><p>Keep KinBridge running quietly in the tray with quick access to updates, diagnostics, and taskbar recovery.</p></div><input type="checkbox" '+(state.trayMode?'checked':'')+' onchange="send(\'trayMode\',{enabled:this.checked})"></label>'+
        '<label><div><b>Coordinated / staggered startup</b><p>Launch KinBar first, then KinDeck (+2.2s), then KinPulse (+4.4s) via KinBridge to keep Windows sign-in snappy.</p></div><div class="actions">'+btn('Launch enabled apps now',"send('staggerLaunchNow')")+'<input type="checkbox" aria-label="Coordinated / staggered startup" '+(state.coordinatedStartup?'checked':'')+' onchange="send(\'coordinatedStartup\',{enabled:this.checked})"></div></label>'+
        '<label><div><b>Start KinBridge with Windows</b><p>Open KinBridge when you sign in.</p></div><input type="checkbox" '+(state.launch?'checked':'')+' onchange="send(\'startup\',{enabled:this.checked})"></label>'+
        appStartupRows+'</div>'+
        '<div class="sub"><h2>Power &amp; performance</h2></div>'+
        (()=>{
            const pm=state.powerMode||{batterySaverAuto:true,batterySaverForced:false,gamingModeForced:false,lowRamMode:false,lowRamDetected:false,totalRamGb:0,onBattery:false}
            const ramHint=(pm.totalRamGb?pm.totalRamGb.toFixed(1)+' GB RAM detected':'System RAM')+(pm.lowRamDetected?' · Auto-enabled on low-RAM PCs':'')+' — slows telemetry polling, caps clipboard images, and trims animations.'
            const batHint='Automatically slow telemetry polling and disable decorative glass animations when on battery'+(pm.onBattery?' (currently on battery)':'')+' or Windows Energy Saver.'
            return '<div class="box stack">'+
                '<label><div><b>Automatic battery-saving mode</b><p>'+esc(batHint)+'</p></div><input type="checkbox" '+(pm.batterySaverAuto?'checked':'')+' onchange="send(\'powerMode\',{batterySaverAuto:this.checked,batterySaverForced:'+(!!pm.batterySaverForced)+',gamingModeForced:'+(!!pm.gamingModeForced)+',lowRamMode:'+(!!pm.lowRamMode)+'})"></label>'+
                '<label><div><b>Battery-saving mode (force on)</b><p>Always run in quiet low-power mode even when plugged into AC power.</p></div><input type="checkbox" '+(pm.batterySaverForced?'checked':'')+' onchange="send(\'powerMode\',{batterySaverAuto:'+(!!pm.batterySaverAuto)+',batterySaverForced:this.checked,gamingModeForced:'+(!!pm.gamingModeForced)+',lowRamMode:'+(!!pm.lowRamMode)+'})"></label>'+
                '<label><div><b>Gaming mode</b><p>Hide KinBar and pause background telemetry/watchers across the suite (also activates automatically in fullscreen).</p></div><input type="checkbox" '+(pm.gamingModeForced?'checked':'')+' onchange="send(\'powerMode\',{batterySaverAuto:'+(!!pm.batterySaverAuto)+',batterySaverForced:'+(!!pm.batterySaverForced)+',gamingModeForced:this.checked,lowRamMode:'+(!!pm.lowRamMode)+'})"></label>'+
                '<label><div><b>Low-memory mode (4 GB RAM tuning)</b><p>'+esc(ramHint)+'</p></div><input type="checkbox" '+(pm.lowRamMode?'checked':'')+' onchange="send(\'powerMode\',{batterySaverAuto:'+(!!pm.batterySaverAuto)+',batterySaverForced:'+(!!pm.batterySaverForced)+',gamingModeForced:'+(!!pm.gamingModeForced)+',lowRamMode:this.checked})"></label>'+
                '</div>'
        })()+
        '<div class="sub"><h2>Backup &amp; restore</h2></div>'+
        '<div class="box stack"><label><div><b>CoreKin suite backup</b><p>Save or restore settings, themes, layouts, and fences across KinBridge, KinBar, KinDeck, and KinPulse. WebView cache and temp files are excluded.</p></div>'+
        '<div class="actions">'+btn('Export backup (.zip)',"send('backupSuite')")+btn('Restore backup…',"send('restoreSuite')")+'</div></label></div>'
}
$('main').innerHTML='<header class="between"><h1>'+esc(heading)+'</h1>'+action+'</header>'+page
if(tab==='Setup'&&!trial) document.querySelector('.end .primary').disabled=!picked.some(Boolean)
}
send('ready')
