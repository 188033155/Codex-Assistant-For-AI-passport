"""Exercise the shipped Windows executable over its real TLS, pipe and stdio transports."""
import json
import array
import os
from pathlib import Path
import socket
import ssl
import struct
import subprocess
import tempfile
import time
import unittest
import uuid

EXE = Path(__file__).resolve().parents[1] / 'build/windows/CodexPassport.exe'

class BridgeTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.TemporaryDirectory()
        with socket.socket() as probe:
            probe.bind(('127.0.0.1', 0))
            cls.port = probe.getsockname()[1]
        cls.env = dict(os.environ, PASSPORT_DATA=cls.temp.name, PASSPORT_PIPE=uuid.uuid4().hex,
                       PASSPORT_BIND='127.0.0.1', PASSPORT_PORT=str(cls.port))
        subprocess.run([EXE, 'init'], env=cls.env, check=True)
        cls.cfg = json.loads((Path(cls.temp.name) / 'pair.json').read_text())
        cls.service = cls.start('console')
        assert cls.service.stdout.readline().strip() == 'READY', cls.service.stderr.read()
        cls.addClassCleanup(cls.clean)
        cls.mcp = cls.start('mcp')
        ctx = ssl.create_default_context(cadata=cls.cfg['cert'])
        cls.tls = ctx.wrap_socket(socket.create_connection(('127.0.0.1', cls.port), 8), server_hostname='passport.local')
        cls.tls.settimeout(12)
        cls.wire = cls.tls.makefile('rwb', buffering=0)

    @classmethod
    def start(cls, mode):
        return subprocess.Popen([EXE, mode], env=cls.env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                stderr=subprocess.PIPE, encoding='utf-8', bufsize=1)

    @classmethod
    def clean(cls):
        for attr in ['wire','tls']:
            obj = getattr(cls,attr,None)
            if obj: obj.close()
        for proc in [getattr(cls,'mcp',None),cls.service]:
            if proc:
                try: proc.communicate('\n' if proc is cls.service else '', timeout=4)
                except subprocess.TimeoutExpired:
                    proc.kill();proc.communicate()
        cls.temp.cleanup()

    def exact(self,n):
        data=bytearray()
        while len(data)<n:
            chunk=self.wire.read(n-len(data))
            if not chunk: raise EOFError('device link closed')
            data.extend(chunk)
        return bytes(data)

    def exchange(self,op='sync',**args):
        msg=dict(op=op,key=self.cfg['key'],id='',index=-1)
        if getattr(self,'voice_device',False): msg['version']=2
        msg.update(args)
        data=json.dumps(msg,ensure_ascii=False).encode()
        self.wire.write(struct.pack('>I',len(data))+data)
        n,=struct.unpack('>I',self.exact(4))
        return json.loads(self.exact(n))

    def send(self,method,i=None,**params):
        msg=dict(jsonrpc='2.0',method=method,params=params)
        if i is not None: msg['id']=i
        self.mcp.stdin.write(json.dumps(msg)+'\n');self.mcp.stdin.flush()

    def recv(self): return json.loads(self.mcp.stdout.readline())

    def wait_card(self,text=None):
        for _ in range(60):
            c=self.exchange()['card']
            if c and (text is None or text in c['text']): return c
            time.sleep(.05)
        self.fail('card did not arrive')

    def hook(self,event,**fields):
        p=self.start('hook')
        msg=dict(hook_event_name=event,session_id='abcdef000',cwd='C:/project')
        msg.update(fields)
        p.stdin.write(json.dumps(msg)+'\n');p.stdin.close();p.stdin=None
        return p

    def mic_end(self,marker=0):
        self.wire.write(struct.pack('>I',marker))
        size,=struct.unpack('>I',self.exact(4))
        return json.loads(self.exact(size))

    def upload_pcm(self,card_id,pcm):
        self.assertTrue(self.exchange(op='record',id=card_id)['ready'])
        for i in range(0,len(pcm),1024):
            block=pcm[i:i+1024]
            self.wire.write(struct.pack('>I',len(block))+block)
        return self.mic_end()

    def speech_status(self):
        path=chr(92)*2+'.'+chr(92)+'pipe'+chr(92)+self.env['PASSPORT_PIPE']
        with open(path,'r+b',buffering=0) as local:
            body=b'{"op":"speech_status"}'
            local.write(struct.pack('>I',len(body))+body)
            size,=struct.unpack('>I',local.read(4))
            return json.loads(local.read(size))

    def test_voice_roundtrip(self):
        self.voice_device=True
        self.exchange(version=2)
        session=str(uuid.uuid4())
        phrase='今天天气很好，我们一起去公园散步。'
        message=phrase+'本次检查已经完成。'*17
        p=self.hook('Stop',session_id=session,last_assistant_message=message)
        try:
            card=self.wait_card(phrase)
            self.assertTrue(card['voice'])
            offset=0; pages=0
            def read_chunk(start,**settings):
                chunk=self.exchange(op='audio',id=card['id'],offset=start,**settings)
                return self.exact(chunk['bytes']),chunk['next']
            while offset >= 0:
                data,following=read_chunk(offset)
                self.assertGreater(len(data),0)
                if offset==0:
                    replay,replay_next=read_chunk(0)
                    self.assertEqual(replay_next,following)
                    # 180 ms of bell, 30 ms of silence, then unchanged narration.
                    chime=data[:6720]
                    self.assertGreater(max(array.array('h',chime)),6000)
                    self.assertEqual(chime[5760:],bytes(960))
                    self.assertNotEqual(replay[:6720],chime)
                    self.assertGreater(len(data),len(chime))
                    durations=[]
                    for speed in (100,150,200,250,300):
                        spoken,end=read_chunk(0,speechRate=speed)
                        self.assertEqual(end,following)
                        durations.append(len(spoken)/32000)
                    for expected,actual in zip((1,1.5,2,2.5,3),durations):
                        self.assertAlmostEqual(durations[0]/actual,expected,delta=0.08*expected,
                                               msg='speech rate with real Windows voice')
                    print('Chinese narration duration (100/150/200/250/300%):',durations)
                    for unsupported in (125,'200'):
                        legacy,_=read_chunk(0,speechRate=unsupported)
                        self.assertAlmostEqual(len(legacy)/32000,durations[0],delta=0.1)
                else:
                    self.assertNotEqual(data[:6720],chime)
                pages+=1
                self.assertTrue(following==-1 or following>offset)
                offset=following
            self.assertGreater(pages,1)
            self.assertFalse(self.exchange(op='record',id='0'*32)['ready'])
            self.assertTrue(self.exchange(op='record',id=card['id'])['ready'])
            self.assertIn('取消',self.mic_end(0xffffffff)['error'])
            self.assertTrue(self.exchange(op='record',id=card['id'])['ready'])
            self.assertIn('太短',self.mic_end()['error'])
            # Synthesize a known microphone fixture with the same Windows voice as the service.
            script="$asm=[Reflection.Assembly]::LoadFrom($env:PASSPORT_TEST_EXE);$pcm=$asm.GetType('Passport.Inbox').GetMethod('SpeakAtRate').Invoke($null,@($env:PASSPORT_TEST_PHRASE,100));[Console]::OpenStandardOutput().Write($pcm,0,$pcm.Length)"
            pcm=subprocess.check_output(['powershell','-NoProfile','-Command',script],env=dict(self.env,PASSPORT_TEST_EXE=str(EXE),PASSPORT_TEST_PHRASE=phrase),timeout=12)
            self.assertGreater(len(pcm),8000)
            self.assertIn('太轻',self.upload_pcm(card['id'],bytes(32000))['error'])
            silent=self.speech_status()
            self.assertEqual((silent['outcome'],silent['durationMs'],silent['peak']),('near_silence',1000,0))
            self.assertEqual(self.upload_pcm(card['id'],pcm),{'ok':True})
            first=self.wait_card('公园')
            weak=array.array('h',(round(s/10) for s in array.array('h',pcm))).tobytes()
            self.assertEqual(self.upload_pcm(first['id'],weak),{'ok':True})
            level=self.speech_status()
            self.assertEqual(level['outcome'],'draft')
            self.assertGreater(level['gain'],1)
            print('Weak speech: gain',level['gain'],'confidence',level['confidence'])
            draft=self.wait_card('公园');self.assertNotEqual(draft['id'],card['id'])
            self.assertEqual(draft['options'][0],'发送到原会话')
            self.assertIsNone(p.poll())
            self.send('tools/call',19,name='passport_notify',arguments=dict(kind='done',source='test',text='旧通知'))
            self.assertFalse(self.recv()['result']['isError'])
            waiting=self.exchange(id=draft['id'],index=0)['card']
            self.assertEqual(waiting['text'],'正在等待 Codex 回应。')
            self.assertTrue(waiting['voice'])
            self.assertEqual(self.exchange(id=draft['id'],index=0)['card']['id'],waiting['id'])
            result=json.loads(p.communicate(timeout=6)[0]);self.assertEqual(result['decision'],'block')
            self.assertIn(draft['text'],result['reason'])
            self.send('tools/call',20,name='passport_notify',arguments=dict(kind='done',source='test',text='新回复'))
            self.assertFalse(self.recv()['result']['isError'])
            fresh=self.wait_card('新回复')
            self.assertEqual(self.exchange(id=fresh['id'],index=-1)['card']['id'],waiting['id'])
        finally:
            if p.poll() is None: p.kill();p.communicate()

    def test_roundtrip(self):
        self.send('initialize',1,protocolVersion='2025-06-18');self.assertEqual(self.recv()['result']['protocolVersion'],'2025-06-18')
        self.send('tools/list',2);self.assertEqual(len(self.recv()['result']['tools']),3)
        self.assertIsNone(self.exchange()['card'])
        for i in [3,4]: self.send('tools/call',i,name='passport_ask',arguments=dict(source='project',text='问题'+str(i),options=['稍后','继续']))
        first=self.wait_card(); self.assertIn(first['text'],['问题3','问题4'])
        self.assertEqual(self.exchange(id=first['id'],index=9)['card']['id'],first['id'])
        second=self.exchange(id=first['id'],index=1)['card'] or self.wait_card()
        self.assertNotEqual(second['id'],first['id'])
        self.assertEqual(self.exchange(id=first['id'],index=1)['card']['id'],second['id'])
        self.exchange(id=second['id'],index=0)
        answers={}
        for _ in range(2):
            response=self.recv();answers[response['id']]=json.loads(response['result']['content'][0]['text'])['choice']
        self.assertEqual(answers[int(first['text'][-1])],'继续');self.assertEqual(answers[int(second['text'][-1])],'稍后')
        p=self.hook('Stop',last_assistant_message='构建完成');card=self.wait_card('构建完成')
        self.exchange(id=card['id'],index=2)
        self.assertEqual(json.loads(p.communicate(timeout=3)[0])['decision'],'block')
        p=self.hook('PermissionRequest',tool_name='Bash',tool_input=dict(command='echo ok'));card=self.wait_card('echo ok')
        self.exchange(id=card['id'],index=1)
        self.assertEqual(json.loads(p.communicate(timeout=3)[0])['hookSpecificOutput']['decision']['behavior'],'deny')
        self.send('tools/call',5,name='passport_notify',arguments=dict(kind='failed',source='build',text='构建失败'))
        self.assertFalse(self.recv()['result']['isError']);card=self.wait_card('构建失败')
        audio=self.exchange(op='audio',id=card['id'])['bytes'];self.assertGreaterEqual(audio,0);self.exact(audio)
        print('Local speech PCM bytes:',audio)
        self.exchange(id=card['id'],index=-1)
        self.send('tools/call',6,name='passport_ask',arguments=dict(source='test',text='取消测试',options=['甲','乙']))
        self.wait_card('取消测试');self.send('notifications/cancelled',requestId=6)
        for _ in range(40):
            if self.exchange()['card'] is None: break
            time.sleep(.05)
        self.assertIsNone(self.exchange()['card'])

if __name__=='__main__': unittest.main()
