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
    const defaults=themeDefs[i].defaults
    if(defaults){
        opacity=defaults.opacity
        radius=defaults.radius
        fenceRadius=defaults.fenceRadius
        cardTabs=defaults.cardTabs
        wallpaperEdges=defaults.wallpaperEdges
        circadianGlass=false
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
    if(Object.hasOwn(data,'desktopPreview')){setDesktopPreview(data);return}
    if(data.navigate){go(data.navigate);return}
    if(data.progress){
        if(state) state.transfer=data.progress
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
    // Background telemetry must not replace focused controls or reset a draft.
    const previous=state
    const wasSaved=draft().every((v,i)=>v===saved[i])
    state=data
    const idx=resolveThemeIndex(data.preset,data.accent)
    saved=[idx,data.opacity??55,data.radius??18,data.accent||themeDefs[idx].color,data.wallpaperEdges!==false,data.reactiveLight!==false,!!data.circadianGlass,data.colorMatchMode||'custom',data.fenceRadius??8,!!data.cardTabs]
    const committing=pending==='theme'||pending==='importTheme'
    if(tab!=='KinStudio'||committing||wasSaved)setDraft(saved)
    if(tab==='KinStudio'&&previous&&!committing&&$('scene')){
        refreshRestartPrompt()
        if(!wasSaved){syncEditor();return}
        if(['preset','accent','opacity','radius','wallpaperEdges','reactiveLight','circadianGlass','colorMatchMode','fenceRadius','cardTabs','wallpaperAccent','wallpaperSurface','windowsLight','windowsAccent'].every(k=>previous[k]===data[k]))return
    }
    render()
})
function setup(i){
    picked=state.apps.map((a,j)=>!!a.package && !a.running && !a.installed && (i==null||i===j))
    go('Setup')
}
function studio(i=3){scope=i;studioSection=0;go('KinStudio')}
function pick(i){picked[i]=!picked[i];render()}
function command(label,action,i,cls='',glyph=''){
    return btn(label,"send('"+action+"',{index:"+i+"})",cls,glyph)
}
function cards(choose=false){
    return '<div class="cards">'+state.apps.map((a,i)=>{
        const status=a.running?'Running':a.installed?'Installed':'Not installed'
        const version=a.version||a.package
        const canPick=choose&&!a.installed&&!a.running&&a.package
        if(choose&&!canPick)picked[i]=false
        let actions=''
        if(a.running)actions+=command('Stop','stop',i,'','stop')
        else if(a.installed)actions+=command('Launch','launch',i,'primary','play')
        else if(a.package)actions+=btn('Install','setup('+i+')','primary','plus')
        if(a.installed||a.running)actions+=btn('Customise','studio('+i+')','','Settings')
        if(tab==='Applications'&&a.installed)actions+=command('Uninstall','remove',i,'danger')
        const tag=canPick?'label':'section'
        return `<${tag} class="box product ${canPick?'choose':''}">
            <div class="between"><img src="${pics[i]}" alt="">
                ${canPick?`<input type="checkbox" aria-label="${esc(a.name)}" ${picked[i]?'checked':''} onchange="pick(${i})">`:markStatus(status,a.running)}
            </div>
            <div class="identity"><h3>${esc(a.name)}</h3><small>${version?'v'+esc(version):'Package unavailable'}</small></div>
            <p>${esc(desc[i])}</p>
            ${choose?'':'<div class="actions">'+actions+'</div>'}
        </${tag}>`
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

function navigation(count){
    const nav=k=>{
        const title=k==='Home'?'Overview':k==='Setup'?'Setup guide':k
        const action=k==='Setup'?'setup()':k==='KinStudio'?'studio()':"go('"+k+"')"
        const icon=k==='KinStudio'?'<img width="22" src="Assets/KinStudio.svg" alt="">':ic(k)
        return `<button title="${k}" aria-label="${title}" ${tab===k?'aria-current="page"':''} onclick="${action}">
            ${icon}<span>${title}</span>${k==='Updates'&&count?'<small class="count">'+count+'</small>':''}</button>`
    }
    $('side').innerHTML=`<div class="brand">${mark}<span>KinBridge</span></div>
        <nav aria-label="Workspace">${['Home','Applications','KinStudio'].map(nav).join('')}</nav>
        <hr><nav aria-label="Management">${['Updates','Diagnostics','Setup'].map(nav).join('')}</nav>
        <div class="spacer"></div>${nav('Settings')}
        <div class="foot"><b>CoreKin</b><small>KinBridge v${esc(state.version)}</small></div>`
}
function restartBridge(){
    if(!state.staged||state.checking)return
    if(tab==='KinStudio'&&draft().some((v,i)=>v!==saved[i])&&
        !confirm('Restart KinBridge and discard your unsaved theme changes?'))return
    send('restart')
}
function refreshRestartPrompt(){
    const prompt=$('restartPrompt')
    if(!state.staged||state.checking){prompt?.remove();return}
    if(prompt)return
    $('main').querySelector('header').insertAdjacentHTML('afterend',
        '<div id="restartPrompt" role="status" class="box between"><div class="copy">'+
        '<b>KinBridge update ready</b><p>Restart to install the verified update. KinBridge will reopen automatically.</p></div>'+
        '<div class="actions">'+btn('Restart KinBridge','restartBridge()','primary')+
        btn('Cancel update',"send('cancelUpdate')")+'</div></div>')
}
function render(){
if(!state) return
const main=$('main')
const changing=main.dataset.page!==tab
const focus=document.activeElement
const focusKey=focus?.getAttribute('aria-label')||focus?.getAttribute('onclick')
const detailKey=detail=>detail.id||detail.querySelector('summary').textContent
const openNotes=new Set([...main.querySelectorAll('details[open]')].map(detailKey))
const focusedDetail=focus?.closest('details')?.id
const logOffset=main.querySelector('.diag-log')?.scrollTop
$('shell').classList.toggle('overview',tab==='Home')
main.dataset.page=tab
comparing=false
const apps=state.apps
const appUpdates=apps.filter(a=>a.installed&&(a.update||a.canDownloadOnline))
const managerUpdate=!!(state.release&&state.installedManager)
const totalUpdates=appUpdates.length+(managerUpdate?1:0)
navigation(totalUpdates)
const status=state.updateStatus||(totalUpdates?'Updates available':'Not checked')
const actionLabel=state.checking?'Checking…':'Check all apps'
let bannerAction=''
if(state.checking||state.staged) bannerAction=''
else if(totalUpdates>=2) bannerAction='<div class="actions">'+btn('Update all ('+totalUpdates+')',"send('updateAll')",'primary','Setup')+btn(actionLabel,"send('check')",'','Updates')+'</div>'
else if(managerUpdate) bannerAction='<div class="actions">'+btn('Update KinBridge',"send('download')",'primary','Setup')+btn(actionLabel,"send('check')",'','Updates')+'</div>'
else if(appUpdates.length===1) bannerAction='<div class="actions">'+btn('Update '+appUpdates[0].name,"send('updateAll')",'primary','Setup')+btn(actionLabel,"send('check')",'','Updates')+'</div>'
else bannerAction=btn(actionLabel,"send('check')",'','Updates')
const managerNotes=(state.release&&state.releaseNotes)?renderNotes('Release notes · '+state.release,state.releaseNotes):''
const banner='<div class="box banner"><div class="between"><div class="row">'+ic('check',27)+'<div><b>'+
    esc(status)+'</b><div id="transfer">'+downloadDetails(state.transfer)+'</div><p>Last checked: '+esc(state.lastCheck||'Never')+(totalUpdates?' · '+totalUpdates+(totalUpdates===1?' update ready':' updates ready'):'')+'</p></div></div>'+
    bannerAction+'</div>'+(tab==='Updates'?managerNotes:'')+'</div>'
const pref='<label><div><b>Check for updates automatically</b><p>Check when KinBridge starts, including in the system tray, then every 12 hours.</p></div><input type="checkbox" '+(state.auto?'checked':'')+' onchange="send(\'auto\',{enabled:this.checked})"></label>'+
    (state.installedManager?'<label><div><b>Install verified updates automatically</b><p>Update KinBridge when it closes, and update stopped apps automatically when verified updates are found.</p></div><input type="checkbox" '+(state.installAutomatically?'checked':'')+' onchange="send(\'autoInstall\',{enabled:this.checked})"></label>':
    '<p>Portable copies can check versions. Install KinBridge to enable automatic installation.</p>')
let heading=tab, action='', page=''
if(tab==='Home'){
    heading='Overview'
    action=apps.some(a=>!a.installed&&!a.running&&a.package)
        ?btn('Add apps','setup()','','plus')
        :markStatus(apps.filter(a=>a.running).length+' of '+apps.length+' running',apps.some(a=>a.running))
    page=view(apps.map(a=>a.installed||a.running))+'<div class="sub between"><h2>My applications</h2>'+btn('Manage apps',"go('Applications')",'quiet','right')+'</div>'+cards()+banner
}
if(tab==='Applications'){
    action=btn('Setup guide','setup()','primary','Setup')
    page='<div class="library">'+cards()+'</div><div class="sub between"><h2>Desktop preview</h2>'+btn('Open KinStudio','studio()','quiet','right')+'</div>'+view(apps.map(a=>a.installed||a.running),true)
}
if(tab==='Setup'){
    heading=trial?'Desktop preview':'Choose your apps'
    action=btn('Go to overview',"go('Home')",'quiet','right')
    const options=cards(true)
    if(!apps.some(a=>a.package&&!a.running&&!a.installed)){
        heading='App setup'
        const installed=apps.every(a=>a.installed||a.running)
        page=view(apps.map(a=>a.running||a.installed),true)+
            '<div class="sub between"><h2>'+(installed?'All apps are installed':'No additional packages available')+'</h2>'+
            btn('Manage apps',"go('Applications')",'quiet','right')+'</div>'+options
    }else if(trial){
        page=view(apps.map((a,i)=>a.installed||a.running||picked[i]),true)+
            '<div class="sub between"><p>Preview only. No applications have been installed.</p>'+
            btn('Back to setup','trial=false;render()')+'</div>'
    }else{
    page=view(apps.map((a,i)=>a.installed||a.running||picked[i]),true)+
        '<div class="sub"><h2>Choose one or more</h2><p>Each app works on its own. KinStudio is included with KinBridge.</p></div>'+
        options+'<div class="box sub"><label><div><b>Start installed apps with Windows</b><p>Automatically open your selected apps when you sign in. You can change this anytime in Settings.</p></div><input type="checkbox" '+(startWithWindows?'checked':'')+' onchange="startWithWindows=this.checked"></label></div>'+
        '<div class="actions end">'+btn('Try before installing','trial=!trial;render()')+
        btn('Install selected',"send('install',{selection:picked,startWithWindows})",'primary','Setup')+'</div>'
}
}
if(tab==='KinStudio'){
    const def=themeDefs[t]||themeDefs[0]
    action='<div class="actions"><small id="editing" aria-live="polite"></small>'+btn('Apply to all',"send('theme',{theme:t,preset:'"+def.preset+"',accent:customAccent,opacity,radius,wallpaperEdges,reactiveLight,circadianGlass,colorMatchMode,fenceRadius,cardTabs})",'primary','tick')+'</div>'
    page=studioLayout()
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
        return '<div class="update-row"><div class="between"><img width="38" src="'+pics[i]+'" alt=""><div><b>'+esc(a.name)+'</b> <small>· '+esc(channel)+'</small><p>'+localTxt+' · '+onlineTxt+'</p></div><div class="actions">'+act+'</div></div>'+appNotes+'</div>'
    }).join('')
    const healthRows=apps.map((a,i)=>{
        const detail=a.running?('PID '+esc(a.pid??'?')+' · v'+esc(a.version??'?')+(a.pingMs!=null?(a.pingOk?' · '+a.pingMs+' ms':' · ping failed'):'')):'Not running'
        return '<div class="between"><img width="30" src="'+pics[i]+'" alt=""><div><b>'+esc(a.name)+'</b><p>'+detail+'</p></div>'+markStatus(a.running?'Connected':'Offline',a.running)+'</div>'
    }).join('')
    const pipeNote=state.pipeError?'<p class="warn">Last pipe error: '+esc(state.pipeError)+'</p>':''
    page=banner+
        '<div class="sub"><h2>Applications</h2><p>Check each app separately. KinBridge closes and reopens running apps during updates.</p></div>'+
        '<div class="box stack versions">'+appRows+'</div>'+
        '<div class="sub between"><h2>Live suite health</h2>'+btn('Ping apps',"send('pingSuite')")+'</div>'+
        '<div class="box stack health">'+healthRows+pipeNote+'<small>Last ping: '+esc(state.lastPing||'Not pinged')+'</small></div>'+
        '<div class="sub"><h2>Update preferences</h2></div><div class="box stack">'+pref+'</div>'
}
if(tab==='Diagnostics'){
    action='<div class="actions">'+btn('Refresh & ping',"send('diagnostics')",'','Updates')+btn('Copy report',"send('copyDiagnostics')",'primary')+'</div>'
    page=diagnosticsLayout(apps,state.diagnostics)
}
if(tab==='Settings'){
    const order=['1st (0s)','2nd (+2.2s)','3rd (+4.4s)']
    const appStartupRows=apps.map((a,i)=>{
        const hint=!a.installed
            ?'Install '+a.name+' first to enable automatic startup.'
            :state.coordinatedStartup
                ?'Staggered startup · launches '+(order[i]||'after previous apps')+' via KinBridge.'
                :'Automatically open '+a.name+' when you sign in.'
        return '<label class="startApp"><img src="'+pics[i]+'" width="34" alt=""><div><b>Start '+esc(a.name)+' with Windows</b><p>'+esc(hint)+'</p></div><input type="checkbox" '+(a.startup?'checked':'')+' '+(a.installed?'':'disabled')+' onchange="send(\'appStartup\',{index:'+i+',enabled:this.checked})"></label>'
    }).join('')
    page='<div class="settings"><section><h2>General</h2><div class="stack box">'+
        '<label><div><b>Close to system tray</b><p>Keep KinBridge running in the tray when you close this window.</p></div><input type="checkbox" '+(state.trayMode?'checked':'')+' onchange="send(\'trayMode\',{enabled:this.checked})"></label>'+
        '</div></section><section><h2>Startup</h2><div class="stack box"><label><div><b>Coordinated / staggered startup</b><p>Space out app launches at sign-in, starting with KinBar, then KinDeck and KinPulse.</p></div><div class="actions">'+btn('Launch enabled apps now',"send('staggerLaunchNow')")+'<input type="checkbox" aria-label="Coordinated / staggered startup" '+(state.coordinatedStartup?'checked':'')+' onchange="send(\'coordinatedStartup\',{enabled:this.checked})"></div></label>'+
        '<label><div><b>Start KinBridge with Windows</b><p>Open KinBridge when you sign in.</p></div><input type="checkbox" '+(state.launch?'checked':'')+' onchange="send(\'startup\',{enabled:this.checked})"></label>'+
        appStartupRows+'</div></section><section><h2>Updates</h2><div class="stack box">'+pref+'</div></section>'+
        '<section><h2>Power &amp; performance</h2>'+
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
        '</section><section><h2>Backup &amp; restore</h2>'+
        '<div class="box stack"><label><div><b>CoreKin suite backup</b><p>Save or restore settings, themes, layouts, and fences across KinBridge, KinBar, KinDeck, and KinPulse. WebView cache and temp files are excluded.</p></div>'+
        '<div class="actions">'+btn('Export backup (.zip)',"send('backupSuite')")+btn('Restore backup…',"send('restoreSuite')")+'</div></label></div></section></div>'
}
main.innerHTML='<header class="between"><h1>'+esc(heading)+'</h1>'+action+'</header>'+page
refreshRestartPrompt()
if(tab==='KinStudio')drawScene()
updatePreviewStyles()
if(changing){
    if(!matchMedia('(prefers-reduced-motion: reduce)').matches)
        main.animate([{opacity:.3,transform:'translateY(5px)'},{opacity:1,transform:'none'}],{duration:210,easing:'ease-out'})
}else{
    for(const note of main.querySelectorAll('details'))note.open=openNotes.has(detailKey(note))
    const log=main.querySelector('.diag-log')
    if(log&&logOffset!=null)log.scrollTop=logOffset
    if(focusedDetail)$(focusedDetail)?.querySelector(focus.matches('pre')?'pre':'summary')?.focus({preventScroll:true})
    if(focusKey) [...document.querySelectorAll('button,input')].find(el=>(el.getAttribute('aria-label')||el.getAttribute('onclick'))===focusKey)?.focus({preventScroll:true})
}
const install=main.querySelector('.end .primary')
if(install)install.disabled=!picked.some(Boolean)
}
send('ready')
