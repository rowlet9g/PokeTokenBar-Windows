# PokeTokenBar for Windows 1.0.8

## 변경

- **플로팅 알을 한 번 클릭하면 메인 창이 열리고, 다시 클릭하면 닫힙니다.** 부화 전에도 포켓몬과 같은 방식으로 사용할 수 있습니다.
- 알을 드래그하면 창을 열지 않고 위치만 옮깁니다. 우클릭 메뉴도 그대로 사용할 수 있습니다.
- 알 클릭 시 기도 횟수 집계, 기도 효과 및 30회마다 실행되던 사용량 새로고침을 제거했습니다. 정기 새로고침과 토큰 사용량에 따른 부화는 그대로 유지됩니다.

## 설치와 업데이트

- v1.0.0–v1.0.7 설치판에서는 **설정 → 앱 업데이트**에서 v1.0.8을 확인하고 적용할 수 있습니다. 앱을 정상 종료한 뒤 최종 저장 데이터와 설정을 백업하고 설치 후 다시 실행합니다.
- [Windows x64 설치 파일](https://github.com/rowlet9g/PokeTokenBar-Windows/releases/download/v1.0.8/PokeTokenBar-1.0.8-win-x64-setup.exe) · [Portable ZIP](https://github.com/rowlet9g/PokeTokenBar-Windows/releases/download/v1.0.8/PokeTokenBar-1.0.8-win-x64.zip)
- Windows 10 이상 x64 지원, .NET 런타임 포함. Portable과 v0.7.0 이하에서는 기존 앱 종료 후 수동 업데이트.
- 사용자 데이터 위치는 기존 `%USERPROFILE%\.poketokenbar` 유지.
- `SHA256SUMS.txt`, `release-manifest.json` 및 이미지 출처·라이선스 고지 포함. Authenticode 코드 서명은 미제공.

## 검증

- Release 빌드 경고·오류 0건, 전체 369개 테스트 통과.
- 이전 버전의 알을 저장하고 다시 불러오거나 다른 PC로 이전할 때 부화 진행량·예정된 포켓몬·등급 보장 정보가 유지되는지 검증.
- 기존 기도 횟수가 부화 후 다음 알에 이어지지 않는지 검증.
- 릴리스 워크플로에 업데이트 도우미의 정상 종료 대기·최종 저장 백업·경로 처리·데이터 보존·재실행 통합 시험 포함.
