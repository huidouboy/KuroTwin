"""库洛游戏双渠道。只改本地启动器的游戏列表、界面素材及侧栏状态。"""
import base64, copy, hashlib, io, json, os, re, subprocess, sys, tempfile, zipfile
from pathlib import Path
from urllib.parse import urlsplit
P=None
ACTIVE_VERSION=None
CONF = Path('Assets/KRApp.conf')
WEB = Path('krfeapp.dat')
ICON = Path('Assets/GameIcons/haru_bilibili.ico')
STATE = Path('kr_game_cache/platform_ui_state.bin')
IDENT = 'HaruBili'
GID = 'G148B'
FIELDS = set('pkgId resId appKey serverCode gameIcon enableRoleComponent configUrl iconConfigUrl backUpConfigUrl backUpIconConfigUrl'.split())

def check(ok, message):
    if not ok:
        raise ValueError(message)

def sha(data):
    return hashlib.sha256(data).hexdigest()

def md5(data):
    return hashlib.md5(data).hexdigest()

def conv(data):
    return bytes(n ^ 99 for n in data)

def decode(data):
    return json.loads(conv(base64.b64decode(data.strip(), validate=True)).decode('utf-8-sig'))

def encode(obj):
    return base64.b64encode(conv(json.dumps(obj,ensure_ascii=False,indent=4).replace('\n','\r\n').encode()))

def readjson(path):
    return json.loads(path.read_text('utf-8-sig'))

def contents(path):
    return path.read_bytes() if path.exists() else None

def check_path(path, old):
    check(not path.is_symlink() and contents(path)==old, '文件变化，请重试：'+str(path))

def replace(path, old, data):
    check_path(path, old)
    if data is None:
        path.unlink()
        return
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent,delete=False) as f:
        tmp=Path(f.name)
        f.write(data)
    try:
        check(tmp.read_bytes()==data, '写入验证失败')
        check_path(path,old)
        os.replace(tmp,path)
    finally:
        tmp.unlink(missing_ok=True)

def commit(changes):
    done=[]
    try:
        for f,old,new in changes:
            if old==new: continue
            replace(f,old,new)
            done.append((f,old,new))
            check_path(f,new)
    except BaseException:
        for f,old,new in reversed(done):
            replace(f,new,old)
        raise

def verified(root, rel, data):
    entry=readjson(root/'filechecklist.json')[str(rel)]
    return data is not None and len(data)==int(entry['size']) and md5(data)==entry['md5'].lower()

def one(obj,name,gid):
    matches=[g for g in obj['games'] if g['gameIdentity']==name or g['gameId']==gid]
    check(len(matches)==1 and matches[0]['gameIdentity']==name and matches[0]['gameId']==gid,'游戏标识已变化：'+name)
    return matches[0]

import winreg
DATA=Path('kr_game_cache/kr_game_temp.bin')
DEFAULT_CN='Punishing Gray Raven Game'
DEFAULT_B='Punishing Gray Raven bilibili Game'
CHANNEL_HASH='6e664e23831dc0d08add4177450de55c120f0a9fc895864156a635be9dae7f39'
CHANNEL_DATA='ewogICJhcHBLZXkiOiAicTdMbTJYdjlQejRSYUs4dE55NUJjSDNXc0Y2RWpEMEciLAogICJiYWNrVXBDb25maWdVcmwiOiAiaHR0cHM6Ly9wcm9kLXZvbGNkbi1nYW1lc3RhcnRlci5rdXJvZ2FtZS54eXovbGF1bmNoZXIvZ2FtZS8xMDAxMV9xN0xtMlh2OVB6NFJhSzh0Tnk1QmNIM1dzRjZFakQwRy9HMTQ4L2JpbGliaWxpL2luZGV4Lmpzb24iLAogICJiYWNrVXBJY29uQ29uZmlnVXJsIjogImh0dHBzOi8vcHJvZC12b2xjZG4tZ2FtZXN0YXJ0ZXIua3Vyb2dhbWUueHl6L2xhdW5jaGVyL2dhbWUvMTAwMTFfcTdMbTJYdjlQejRSYUs4dE55NUJjSDNXc0Y2RWpEMEcvRzE0OC9iaWxpYmlsaS9pY29uLmpzb24iLAogICJjb25maWdVcmwiOiAiaHR0cHM6Ly9wcm9kLWNuLWFsaWNkbi1nYW1lc3RhcnRlci5rdXJvZ2FtZS5jb20vbGF1bmNoZXIvZ2FtZS8xMDAxMV9xN0xtMlh2OVB6NFJhSzh0Tnk1QmNIM1dzRjZFakQwRy9HMTQ4L2JpbGliaWxpL2luZGV4Lmpzb24iLAogICJlbmFibGVSb2xlQ29tcG9uZW50IjogIjAiLAogICJpY29uQ29uZmlnVXJsIjogImh0dHBzOi8vcHJvZC1jbi1hbGljZG4tZ2FtZXN0YXJ0ZXIua3Vyb2dhbWUuY29tL2xhdW5jaGVyL2dhbWUvMTAwMTFfcTdMbTJYdjlQejRSYUs4dE55NUJjSDNXc0Y2RWpEMEcvRzE0OC9iaWxpYmlsaS9pY29uLmpzb24iLAogICJwa2dJZCI6ICJBMTUwOCIsCiAgInJlc0lkIjogIjEwMDExIiwKICAic2VydmVyQ29kZSI6ICJiaWxpYmlsaSIKfQ=='

def barrier(action):
    print('!'+action,flush=True)
    response=sys.stdin.readline().strip()
    check(response=='ok',response or '未能完成启动器状态检查。')

def ensure_closed():
    barrier('commit')

def current(root):
    v=versions.get(root)
    if v and re.fullmatch(r'\d+\.\d+\.\d+\.\d+',v):
        return root/v

def absolute(value):
    if not value or not isinstance(value,str):return None
    value=os.path.expandvars(value.strip().strip('"'))
    path=Path(value)
    if not path.is_absolute() or len(path.drive)!=2:return None
    return path

def cache(data):
    model=decode(data) if data else {}
    resources=model.get('resources') or '[]'
    entries=json.loads(resources) if isinstance(resources,str) else resources
    check(isinstance(entries,list) and all(isinstance(v,dict) for v in entries),'资源缓存格式变化')
    return model,entries

def matches(entries,rid):
    return [r for r in entries if str(r.get('resId',''))==rid and (r.get('bundleName') or 'default')=='default']

def confirmed(folder):
    f=folder/'launcherDownloadConfig.json'
    if f.is_file():
        try:return str(readjson(f)['appId'])
        except (ValueError,KeyError):return 'unknown'
    return None

def is_bili(folder):
    return (folder/'PGR.exe').is_file() and confirmed(folder)=='10011'

def candidates_for_bili(paths):
    for root in paths:
        yield root
        yield root/DEFAULT_B
        yield root/DEFAULT_CN
        raw=contents(root/DATA)
        if raw:
            try:
                model,entries=cache(raw)
                for val in [model]+matches(entries,'10011'):
                    path=absolute(val.get('installDirPath'))
                    if path: yield path
            except (KeyError,ValueError,TypeError):pass

def endpoints(raw,paths,manual):
    model,entries=cache(raw)
    catalog={}
    for rid,default in [('10012',DEFAULT_CN),('10011',DEFAULT_B)]:
        records=matches(entries,rid)
        check(len(records)<=1,'发现重复的战双资源登记：'+rid)
        d=absolute(records[0].get('installDirPath')) if records else None
        check(not records or d is not None,'无效的战双安装目录 '+rid)
        directory=d or P/default
        channel=confirmed(directory)
        check(channel in [None,rid], '战双目录实际渠道与登记不符：'+str(directory))
        check(not (directory/'PGR.exe').exists() or channel==rid, '无法验证战双所属渠道：'+str(directory))
        if not records and directory.is_dir() and not channel:
            check(not any(directory.iterdir()),'默认游戏目录已被其他文件占用：'+str(directory))
        catalog[rid]=directory
    old=catalog['10011']
    if manual:
        target=manual.resolve()
        check(is_bili(target),'请选择包含 PGR.exe 和 10011 资源记录的 B 服游戏文件夹。')
    elif is_bili(old):
        target=old
    else:
        dirs=set(d.resolve() for d in candidates_for_bili(paths) if is_bili(d))
        check(len(dirs)<=1,'找到多个 B 服，请指定需要管理的 PGR.exe。')
        target=next(iter(dirs),old)
    cn=catalog['10012'].resolve()
    target=target.resolve()
    for f in [cn,target]:
        check(len(f.parts)>1 and f!=P and f not in P.parents,'客户端不能位于盘符根目录、启动器根目录或它的上级目录。')
        for area in [P/'kr_game_cache',P/'KuroBiliBackup',P/ACTIVE_VERSION]:
            check(not overlaps(f,area),'游戏路径与启动器内部文件冲突。')
    check(not overlaps(cn,target),'两个战双客户端的目录不能相同或相互包含。')
    for entry in entries:
        if str(entry.get('resId')) in ['10011','10012']:continue
        loc=absolute(entry.get('installDirPath'))
        if loc:check(not overlaps(loc,target) and not overlaps(loc,cn),'战双目录与其他游戏重叠。')
    check(not overlaps(P/'Wuthering Waves Game',target),'B 服与鸣潮目录重叠。')
    print('战双官服：',cn,'（已识别）' if (cn/'PGR.exe').exists() else '（未检测到完整客户端）')
    print('战双 B 服：',target,'（已识别）' if is_bili(target) else '（未安装或下载未完成）')
    # 未安装时不伪造资源记录。只在核对了现有客户端标识后补登记。
    b=matches(entries,'10011')
    if is_bili(target) and (not b or old.resolve()!=target):
        if b:
            check(not old.exists() or (old.is_dir() and not any(old.iterdir())),'已有下载进度，请先在库洛启动器处理。')
            check(old.drive==target.drive or Path(old.anchor).is_dir(),'原安装盘不在线，停止改绑。')
            b[0]['installDirPath']=str(target)
        else:
            entries.append(dict(resId='10011',bundleName='default',installDirPath=str(target)))
        model['resources']=json.dumps(entries,ensure_ascii=False,separators=(',',':')) if isinstance(model.get('resources',''),str) else entries
        return encode(model)
    return raw

def overlaps(a,b):
    a,b=a.resolve(),b.resolve()
    return a==b or a in b.parents or b in a.parents

def source_for(base,paths,ico):
    # 渠道参数来自本机 B 服启动器 3.2.0.0 的出厂游戏条目，只包含公共产品配置。
    a=one(base,'Haru','G148')
    raw=base64.b64decode(CHANNEL_DATA,validate=True)
    check(sha(raw)==CHANNEL_HASH,'内置渠道参数已变化')
    fields=json.loads(raw)
    newicon=None
    for candidate in paths:
        if candidate==P or not (candidate/'launcher.exe').is_file(): continue
        root=current(candidate)
        if not root:continue
        blob=(root/CONF).read_bytes()
        if not verified(root,CONF,blob):continue
        obj=decode(blob)
        if str(obj.get('appId'))!='10011':continue
        game=one(obj,'Haru','G148')
        check(game['serverCode']=='bilibili' and game['resId']=='10011','B 服本地配置已变化')
        fields={k:game[k] for k in FIELDS if k!='gameIcon'}
        check(fields['appKey']==obj.get('appKey'),'B 服渠道标识变化')
        data=contents(root/ICON)
        if data and verified(root,ICON,data):newicon=data
        print('使用本地 B 服启动器的渠道信息。')
        break
    else:
        print('使用内置 B 服渠道信息，无需安装单独的 B 服启动器。')
    b=copy.deepcopy(a)
    b.update(fields,gameIcon='GameIcons/haru_bilibili.ico')
    return build_game(base,{'appId':'10011','appKey':fields['appKey'],'games':[b]}),newicon or ico

def build_game(base,bili):
    check(str(base['appId'])=='10003' and base['launcherIdentity']=='Platform' and str(bili['appId'])=='10011','渠道不匹配')
    check(one(base,'Aki','G152')['serverCode']=='official','鸣潮渠道不匹配')
    a=one(base,'Haru','G148')
    b=copy.deepcopy(one(bili,'Haru','G148'))
    check(a['serverCode']=='official' and a['resId']=='10012' and b['serverCode']=='bilibili' and b['resId']=='10011','战双渠道不匹配')
    for x in base['games']+base.get('reservationGames',[]):
        check(x['gameIdentity'].lower()!=IDENT.lower() and x['gameId'].lower()!=GID.lower() and x.get('resId')!='10011','官方列表已有相同条目，请先检查')
    check(a.get('gameStatus')=='online' and b.get('gameStatus','online')=='online','游戏状态异常')
    check(all(a.get(k)==b.get(k) for k in (a.keys()|b.keys())-FIELDS-{'gameStatus'}),'出现未知渠道字段差异')
    check(b['gameIcon']=='GameIcons/haru_bilibili.ico' and b['gameExeName']=='PGR.exe' and b['appKey']==bili['appKey'],'渠道参数已变化')
    for k in FIELDS:
        check(k in b,'缺少字段 '+k)
        if k.endswith('Url'):
            u=urlsplit(b[k])
            check(u.scheme=='https' and (u.hostname or '').endswith(('.kurogame.com','.kurogame.xyz')) and
                  u.path=='/launcher/game/10011_'+b['appKey']+'/G148/bilibili/'+('icon.json' if 'icon' in k.lower() else 'index.json'),'渠道资源地址已变化：'+k)
    b.update(gameId=GID,gameIdentity=IDENT,gameStatus='online')
    check(a['gameDirName']==DEFAULT_CN and not b.get('bundles'),'战双安装布局变化，需要重新核对')
    b['gameDirName']=DEFAULT_B
    b['gameProfilePath']=''
    b['gameName']['zh-Hans']='战双帕弥什（B服）'
    return b

WAVE='AkiBili'
WID='G152B'
WICON=Path('Assets/GameIcons/aki_bilibili.ico')
WDIR='Wuthering Waves bilibili Game'
WOFFICIAL='Wuthering Waves Game'
WEXE='Wuthering Waves.exe'
LEVELS=('UHD','HD','SD')
def wave_entry(base,paths):
    a=one(base,'Aki','G152')
    check(a['resId']=='10003' and a['serverCode']=='official' and a['gameExeName']==WEXE and a['gameDirName']==WOFFICIAL,'鸣潮官服布局变化')
    check(not any(x['gameIdentity'].lower()==WAVE.lower() or x['gameId'].lower()==WID.lower() or x.get('resId')=='10004' for x in base['games']+base.get('reservationGames',[])),'启动器已含鸣潮 B 服或存在同名条目')
    bundlefile=Path(__file__).with_name('waves.json')
    channel=bundlefile.read_bytes()
    check(sha(channel)=='d5373225dc7319243059a5d9be86995303018a5229c0361532f45692934c64e5','鸣潮渠道配置校验失败')
    b=json.loads(channel)
    icon=Path(__file__).with_name('aki_bilibili.ico').read_bytes()
    check(sha(icon)=='bcc5b99157561376039aa841cfa528c925b229e38109b85bc18e475e9af7ed47','鸣潮 B 服图标校验失败')
    for root in paths:
        if root==P or not current(root):continue
        v=current(root)
        local=contents(v/CONF)
        if local is None or not verified(v,CONF,local):continue
        obj=decode(local)
        if str(obj.get('appId'))!='10004':continue
        local_game=one(obj,'Aki','G152')
        check(local_game.get('appKey')==obj.get('appKey'),'鸣潮 B 服本地字段不一致')
        b=copy.deepcopy(local_game)
        break
    check(b['gameId']=='G152' and b['gameIdentity']=='Aki' and b['serverCode']=='bilibili' and b['resId']=='10004' and b['pkgId']=='A1421' and b.get('gameStatus','online')=='online','鸣潮 B 服标识变化')
    check(b['gameDirName']==WOFFICIAL and b['gameExeName']==WEXE and b.get('enableRoleComponent')=='0','鸣潮 B 服客户端布局变化')
    check(all(b.get(k)==a.get(k) for k in set(a)|set(b) if k not in FIELDS|{'gameStatus','prefetchIndexOnCheckUpdate'}),'鸣潮启动配置差异变化，已停止以避免混用')
    check(re.fullmatch('[A-Za-z0-9]{32}',b['appKey']),'渠道参数异常')
    for key in ['configUrl','backUpConfigUrl']:
        u=urlsplit(b[key])
        check(u.scheme=='https' and (u.hostname or '').endswith(('.kurogame.com','.kurogame.xyz')) and u.path=='/launcher/game/10004_'+b['appKey']+'/G152/bilibili/index.json','鸣潮 B 服下载地址变化')
        b['backUpIconConfigUrl' if key.startswith('back') else 'iconConfigUrl']=b[key].rsplit('/',1)[0]+'/icon.json'
    check({x['name'] for x in b['bundles']}==set(LEVELS) and b['defaultBundleName'] in LEVELS,'鸣潮资源档位发生变化')
    b.update(gameId=WID,gameIdentity=WAVE,gameStatus='online',gameDirName=WDIR,gameIcon='GameIcons/aki_bilibili.ico')
    b['gameName']['zh-Hans']='鸣潮（B服）'
    for pack in b['bundles']:
        check(pack['bundleDirName']==WOFFICIAL and pack['launchArgs']==['-krqlv='+pack['name'].lower()],'未知画质包')
        pack['bundleDirName']=WDIR
    return b,icon

def is_wave(folder):
    return (folder/WEXE).is_file() and confirmed(folder)=='10004'

def channel_dirs(paths):
    for root in paths:
        yield root
        yield root/WOFFICIAL
        yield root/WDIR
        if root==P:continue
        raw=contents(root/DATA)
        if raw:
            try:
                model,entries=cache(raw)
                for row in [model]+[e for e in entries if str(e.get('resId'))=='10004']:
                    d=absolute(row.get('installDirPath'))
                    if d:yield d
            except (KeyError,ValueError,TypeError):pass

def wave_paths(raw,paths,manual):
    model,entries=cache(raw)
    bound={}
    forbidden={P/WOFFICIAL,P/DEFAULT_CN,P/DEFAULT_B,P/'kr_game_cache',P/'KuroBiliBackup',P/ACTIVE_VERSION}
    for item in entries:
        d=absolute(item.get('installDirPath'))
        if str(item.get('resId'))!='10004':
            if d:forbidden.add(d)
            continue
        k=item.get('bundleName') or 'default'
        check(k in LEVELS+('default',) and k not in bound and d is not None,'鸣潮 B 服路径记录异常')
        bound[k]=d.resolve()
    def validate(d):
        d=d.resolve()
        check(len(d.parts)>1 and d!=P and d not in P.parents and not any(overlaps(d,o) for o in forbidden),'鸣潮 B 服目录与其他安装或缓存重叠：'+str(d))
        ch=confirmed(d)
        check(ch in [None,'10004'] and (not (d/WEXE).exists() or ch=='10004'),'鸣潮 B 服目录包含其他渠道文件：'+str(d))
        if d not in bound.values() and ch is None and d.exists():check(d.is_dir() and not any(d.iterdir()),'默认的鸣潮 B 服目录已被占用')
    default=(P/WDIR).resolve()
    for d in set(bound.values())|{default}:validate(d)
    active=set(d for d in bound.values() if is_wave(d))
    if manual is not None:
        check(is_wave(manual),'请选择有 10004 资源记录的鸣潮 B 服目录')
        chosen=manual.resolve()
        check(not active or chosen in active,'已有有效的鸣潮 B 服目录，不能直接覆盖。')
        active.add(chosen)
    elif not active:
        discovered={d.resolve() for d in channel_dirs(paths) if is_wave(d)}
        check(len(discovered)<=1,'找到多个鸣潮 B 服目录，请手动定位客户端。')
        active=discovered
    dirty=False
    if len(active)==1:
        chosen=next(iter(active))
        validate(chosen)
        # 只登记核验过的完整客户端。不写安装版本、包清单或下载状态。
        for level in LEVELS:
            old=bound.get(level)
            if old is not None and old!=chosen:
                check(old.exists() and old.is_dir() and not any(old.iterdir()),'已有其他资源目录或安装盘不在线，不能覆盖 '+str(old))
                next(x for x in entries if str(x.get('resId'))=='10004' and x.get('bundleName')==level)['installDirPath']=str(chosen)
                dirty=True
            elif old is None:
                entries.append(dict(resId='10004',bundleName=level,installDirPath=str(chosen)))
                dirty=True
            bound[level]=chosen
    distinct=set(bound.values())|{default}
    check(not any(a!=b and overlaps(a,b) for a in distinct for b in distinct),'鸣潮 B 服的资源目录相互嵌套')
    installed=set()
    for f in active:
        meta=readjson(f/'launcherDownloadConfig.json')
        packs=meta.get('bundles') or {}
        if isinstance(packs,dict):
            installed.update(k for k,item in packs.items() if k in LEVELS and isinstance(item,dict) and item.get('version') and bound.get(k)==f)
    pref=next((level for level in LEVELS if level in installed),'HD')
    print('鸣潮 B 服：',bound.get(pref,default),'（已识别）' if active else '（未安装或下载未完成）')
    if dirty:
        model['resources']=json.dumps(entries,ensure_ascii=False,separators=(',',':')) if isinstance(model.get('resources',''),str) else entries
        raw=encode(model)
    return raw,pref

def frontend(original):
    # 只编辑本机 WebView 的展示资源。网络内容仍从原客户端自带的渠道地址读取。
    out=io.BytesIO()
    with zipfile.ZipFile(io.BytesIO(original)) as z, zipfile.ZipFile(out,'w') as result:
        names=z.namelist()
        check(len(set(names))==len(names) and sum(x.file_size for x in z.infolist())<100_000_000,'界面包结构异常')
        def single(suffix):
            a=[n for n in names if re.fullmatch('assets/index-[A-Za-z0-9_-]+[.]'+suffix,n)]
            check(len(a)==1,'界面资源结构变更：'+suffix)
            return a[0]
        js,css=single('js'),single('css')
        code=z.read(js).decode('utf8')
        style=z.read(css).decode('utf8')
        check('harubili' not in code.lower() and 'akibili' not in code.lower() and '/src/assets/games/aki/game-icon.png' in code and '/src/assets/games/haru/game-icon.png' in code and
              'launcher-sidebar-game-item__icon' in style,'界面素材结构已变化')
        # 复用战双图标、徽标、默认背景，不改变运行时的游戏标识。
        code,n=re.subn(r'/src/assets/games/\$\{(\w+)\}/',r'/src/assets/games/${\1==="harubili"?"haru":\1==="akibili"?"aki":\1}/',code)
        check(n==3,'内置图片定位逻辑变化')
        store=re.findall(r'const (\w+)=\w+\("multiGame",\(\)=>',code)
        check(len(store)==1 and 'servers:' in code and 'gameKey:' in code,'多游戏状态结构变化')
        # 仅展示类请求使用 B 服原始路径，不能将 G148B 用作真实 CDN 目录。
        def path(m):
            typ,v,action=m.groups()
            orig='${'+v+'.appId}_${'+v+'.appKey}/${'+v+'.gameId}/${'+v+'.serverCode}'
            def prefix(key,alias,rid,gid):
                server=store[0]+'().games.find(x=>x.gameKey==="'+key+'").servers.find(x=>x.gameId==="'+alias+'")'
                cond=v+'.gameId==="'+alias+'"&&'+v+'.serverCode==="bilibili"'
                return cond+'?"'+rid+'_"+'+server+'.appKey+"/'+gid+'/bilibili":'
            return '/launcher/'+typ+'/${'+prefix('harubili',GID,'10011','G148')+prefix('akibili',WID,'10004','G152')+'`'+orig+'`}/'+action
        pat=r'/launcher/(app|game)/\$\{(\w+)\.appId\}_\$\{\2\.appKey\}/\$\{\2\.gameId\}/\$\{\2\.serverCode\}/(social|information|background|switch\.json)'
        check(sorted(m[2] for m in re.findall(pat,code))==['background','information','social','switch.json'],'展示资源地址结构变化')
        code=re.sub(pat,path,code)
        style+="""
.launcher-sidebar-game-item[data-entry-key="HaruBili" i]::after,
.launcher-sidebar-game-item[data-entry-key="AkiBili" i]::after {
 content:"B";position:absolute;bottom:1px;right:0;pointer-events:none;z-index:20;
 width:16px;height:16px;border-radius:6px;border:1.5px solid #151728;
 display:grid;place-items:center;color:white;background:#008db9;
 font:bold 12px/1 Arial,sans-serif;box-shadow:0 1px 3px #0006
}
"""
        for item in z.infolist():
            data=code.encode() if item.filename==js else style.encode() if item.filename==css else z.read(item)
            result.writestr(copy.copy(item),data)
    out.seek(0)
    with zipfile.ZipFile(out) as z:
        check(z.testzip() is None,'界面包验证失败')
    return out.getvalue()

def layout(raw,remove=False,level='HD'):
    if remove and raw is None:return None
    d=decode(raw) if raw else {}
    d.setdefault('sidebarGames',[])
    d.setdefault('activeGameScope',{})
    d.setdefault('recentGames',{})
    d.setdefault('pcDevicePromptSuppressions',[])
    if not remove and not d['activeGameScope']:
        d['activeGameScope']=dict(gameIdentity=IDENT,gameId=GID,bundleName='default')
    items=d['sidebarGames']
    recent=d['recentGames']
    scope=d.get('activeGameScope') or {}
    if remove:
        d['sidebarGames']=[i for i in items if i.get('gameIdentity') not in (IDENT,WAVE)]
        recent.pop(IDENT,None)
        recent.pop(WAVE,None)
        if scope.get('gameIdentity')==WAVE or scope.get('gameId')==WID:
            last=(recent.get('Aki') or {}).get('bundleName')
            d['activeGameScope']=dict(gameIdentity='Aki',gameId='G152',bundleName=last if last in LEVELS else 'HD')
        if scope.get('gameIdentity')==IDENT or scope.get('gameId')==GID:
            d['activeGameScope']={'gameIdentity':'Haru','gameId':'G148','bundleName':'default'}
    else:
        fresh=not any(i.get('gameIdentity')==WAVE for i in items)
        for name in ['Aki','Haru',IDENT,WAVE]:
            found=[i for i in items if i['gameIdentity'].lower()==name.lower()]
            check(not found or (len(found)==1 and found[0]['gameIdentity']==name),'侧栏存在重复或不兼容的条目')
            if not found:
                items.append({'gameIdentity':name})
        recent[IDENT]={'gameId':GID,'bundleName':'default'}
        prior=(recent.get(WAVE) or {}).get('bundleName')
        recent[WAVE]=dict(gameId=WID,bundleName=prior if prior in LEVELS else level)
        if fresh:
            d['activeGameScope']=dict(gameIdentity=WAVE,**recent[WAVE])
    return raw if raw and decode(raw)==d else encode(d)

def process(p,paths,mode,manual=None):
    global P,ACTIVE_VERSION
    P=p.parent
    ACTIVE_VERSION=p.name
    for path in (p,p/'Assets',p/'Assets/GameIcons',p.parent/'kr_game_cache',p.parent/'KuroBiliBackup',p.parent/'KuroBiliBackup'/p.name,p.parent/'KuroBiliBackup'/p.name/'dual'):
        check(not path.is_symlink() and not path.is_junction(), '请使用原始安装目录，不支持重定向的启动器内部目录。')
    folder=p.parent/'KuroBiliBackup'/p.name
    trial=folder/'dual-trial'
    store=folder/'dual'
    meta=store/'versions.json'
    record=readjson(meta) if meta.exists() else {}
    before=copy.deepcopy(record)
    def known(f,data):
        if data is None: return False
        h=sha(data)
        if h in record.get(f.name,[]): return True
        opts=[trial/(f.name+'.sha256')]
        if f==CONF: opts.append(folder/'applied.sha256')
        return any(x.is_file() and x.read_text().strip()==h for x in opts)
    backups=[]
    def save(f,d):
        if f.exists():
            check(f.read_bytes()==d,'备份与原件不符：'+str(f))
        else:
            backups.append((f,None,d))
    def original(f,current):
        backup=store/(f.name+'.original')
        if verified(p,f,current):
            if mode!='restore':save(backup,current)
            return current
        check(known(f,current),'发现非本脚本修改的文件：'+str(f))
        for bf in [backup,trial/(f.name+'.original'),folder/(f.name+'.original')]:
            data=contents(bf)
            if verified(p,f,data):
                if mode!='restore':save(backup,data)
                return data
        raise ValueError('找不到同版本原件：'+str(f))
    cfg=(p/CONF).read_bytes()
    web=(p/WEB).read_bytes()
    waveico=contents(p/WICON)
    ico=contents(p/ICON)
    ui=contents(P/STATE)
    olddata=contents(P/DATA)
    newdata=olddata
    orig=original(CONF,cfg)
    origweb=original(WEB,web)
    config=decode(orig)
    check(config['feappMD5'].lower()==md5(origweb),'原版界面与配置不配套')
    if mode=='restore':
        newconfig,newweb=orig,origweb
        newicon=None if known(ICON,ico) else ico
        wicon=None if known(WICON,waveico) else waveico
        newui=layout(ui,True)
        lastui=store/'ui-last.json'
        if lastui.exists() and ui and sha(ui)==readjson(lastui).get('after'):
            prev=readjson(lastui)['before']
            newui=layout(base64.b64decode(prev),True) if prev else None
    else:
        wave,wicon=wave_entry(config,paths)
        check(waveico is None or known(WICON,waveico) or waveico==wicon,'已有未识别的鸣潮 B 服图标')
        bmanual=manual if manual and (manual/WEXE).is_file() else None
        newdata=endpoints(olddata,paths,None if bmanual else manual)
        newdata,pref=wave_paths(newdata,paths,bmanual)
        check(ico is None or known(ICON,ico),'已有未识别的同名图标，停止覆盖')
        entry,newicon=source_for(config,paths,ico)
        if not newicon:
            relative=Path('Assets/GameIcons/haru.ico')
            newicon=(p/relative).read_bytes()
            check(verified(p,relative,newicon),'原版战双图标校验不符')
        # 两个渠道的游戏程序共用本地资料，禁止卸载器清理另一服的截图和个人文件。
        one(config,'Haru','G148')['gameProfilePath']=''
        config['games'].extend([entry,wave])
        newweb=frontend(origweb)
        config['feappMD5']=md5(newweb)
        newconfig=encode(config)
        decoded=decode(newconfig)
        check(decoded['games'].pop()==wave and decoded['games'].pop()==entry,'B 服条目校验失败')
        decoded['feappMD5']=decode(orig)['feappMD5']
        expected=decode(orig)
        one(expected,'Haru','G148')['gameProfilePath']=''
        check(decoded==expected,'其他游戏配置发生变化')
        newui=layout(ui,level=pref)
        if not (store/'platform_ui_state.bin.original').exists():
            prior=contents(trial/'platform_ui_state.bin.original') or ui
            if prior:save(store/'platform_ui_state.bin.original',prior)
        if newui!=ui:
            lastui=store/'ui-last.json'
            prev=json.dumps({'before':base64.b64encode(ui).decode() if ui else None,'after':sha(newui)}).encode()
            backups.append((lastui,contents(lastui),prev))
        if newdata!=olddata and olddata:
            save(store/('kr_game_temp.'+sha(olddata)[:16]+'.original'),olddata)
        for rel,data in [(WICON,wicon),(ICON,newicon),(WEB,newweb),(CONF,newconfig)]:
            hist=record.setdefault(rel.name,[])
            if sha(data) not in hist: hist.append(sha(data))
        if before!=record:
            backups.append((meta,contents(meta),json.dumps(record,indent=2).encode()))
    changes=[(p/WICON,waveico,wicon),(p/ICON,ico,newicon),(p/WEB,web,newweb),(p/CONF,cfg,newconfig),(p.parent/STATE,ui,newui)]
    if newdata!=olddata:
        changes.append((P/DATA,olddata,newdata))
    if mode=='check':
        print('需要应用双服配置。' if any(x!=y for _,x,y in changes) else '双服配置已就绪。')
        return
    if mode=="apply" and not any(x!=y for _,x,y in changes) and not backups:
        print("双服配置已就绪。")
        return
    ensure_closed()
    check(current(P)==p,'操作期间版本发生变化')
    check_path(P/DATA,olddata)
    check_path(P/STATE,ui)
    commit(backups+changes)
    print('已还原原版启动器。' if mode=='restore' else '已确认双服配置：鸣潮官服、战双官服、战双 B 服、鸣潮 B 服。')
    print('备份目录：',store)


if __name__=='__main__':
    try:
        args=json.loads(sys.stdin.readline())
        versions={Path(r):v for r,v in args['versions'].items()}
        p=current(Path(args['root']))
        check(p,'未找到当前版本的启动器。')
        manual=Path(args['manual']) if args.get('manual') else None
        check(args['mode'] in ('check','apply','restore'),'未知模式')
        process(p,list(versions.keys()),args['mode'],manual)
    except PermissionError as e:
        print('!access',flush=True)
        print('没有写入权限：',e.filename)
        sys.exit(3)
    except Exception as e:
        print(str(e))
        sys.exit(1)
