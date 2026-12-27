; FC-LINK test ROM (NROM). The same program runs on both consoles: the role comes from the cable.
; Every iteration exchanges two bytes: a sequence number and the sender's error count.
; Master sends seq, slave sends seq^$FF. With a loopback plug the master gets its own bytes back.
;
; Results in RAM (read by Run-IntegrationTests.ps1):
;   $00 frame counter       $01 role: 1 master, 2 slave, 3 loopback
;   $02 state: 1 handshake, 2 running, 3 no partner
;   $03-$05 bytes OK (24 bit)   $06-$07 data errors   $08-$09 timeouts (while running)
;   $0A partner's error count   $0B joypad 1   $0C joypad 2 (bit 7 = A)
;   $0D successful handshakes   $0E sequence number   $0F failed handshakes
;   $10 $4017 & $0E at boot     $11 = $FC once the program runs
;   $6000 = $FC, $6001 = role   (battery RAM when the header's battery bit is set)

nmi_count  = $00
role       = $01
state      = $02
bytes_ok   = $03
errors     = $06
timeouts   = $08
peer_err   = $0A
pad1       = $0B
pad2       = $0C
handshakes = $0D
seq        = $0E
retries    = $0F
boot_lines = $10
running    = $11

.segment "HEADER"
	.byte "NES", $1A, 1, 0, $00, $00, 0, 0, 0, 0, 0, 0, 0, 0

.include "fc_link.s"

.code

reset:
	sei
	cld
	ldx #$FF
	txs
	inx
	stx $2000
	stx $2001
	stx $4010
	jsr fcl_init
	bit $2002
@vblank1:
	bit $2002
	bpl @vblank1
	ldx #0
	txa
@clear:
	sta $00,x
	sta $0100,x
	inx
	bne @clear
@vblank2:
	bit $2002
	bpl @vblank2
	jsr fcl_init           ; fcl_out was cleared with the zero page
	lda FCL_IN_PORT
	and #$0E
	sta boot_lines
	lda #$80
	sta $2000
	lda #$FC
	sta running
	sta $6000

	jsr fcl_detect
	bne master
	jmp slave

; ---------------------------------------------------------------- master
master:
	lda #1
	sta role
	sta $6001
master_handshake:
	lda #1
	sta state
	jsr wait_frames        ; keep the lines idle long enough for the slave to see it
	lda #$A5
	jsr fcl_master_exchange
	bcs @failed
	cmp #$A5
	beq @loopback
	cmp #$5A
	bne @failed
	beq @linked
@loopback:
	lda #3
	sta role
	sta $6001
@linked:
	inc handshakes
	lda #0
	sta seq
	lda #2
	sta state
	bne master_run
@failed:
	inc retries
	lda #3
	sta state
	jmp master_handshake

master_run:
	lda seq
	jsr fcl_master_exchange
	bcs master_timeout
	ldx role
	cpx #3
	beq @check_loop
	eor #$FF
@check_loop:
	cmp seq
	bne master_error
	jsr count_byte
	jsr error_byte
	sta error_byte_cache
	jsr fcl_master_exchange
	bcs master_timeout
	ldx role
	cpx #3
	bne @two
	cmp error_byte_cache
	bne master_error
@two:
	sta peer_err
	jsr count_byte
	inc seq
	jmp master_run

master_timeout:
	jsr count_timeout
	jmp master_handshake
master_error:
	jsr count_error
	jsr fcl_release
	jmp master_handshake

; ---------------------------------------------------------------- slave
slave:
	lda #2
	sta role
	sta $6001
slave_sync:
	jsr fcl_release
	jsr fcl_wait_idle
	bcc @idle
	lda #3
	sta state
	inc retries
	jmp slave_sync
@idle:
	lda #$5A
	jsr fcl_slave_exchange
	bcc @got
	cmp #FCL_NOSTART
	beq slave_sync         ; the master is not there yet
	inc retries
	jmp slave_sync
@got:
	cmp #$A5
	beq @linked
	inc retries
	jmp slave_sync
@linked:
	inc handshakes
	lda #0
	sta seq
	lda #2
	sta state

slave_run:
	lda seq
	eor #$FF
	jsr fcl_slave_exchange
	bcc @data
	cmp #FCL_NOSTART
	beq slave_sync         ; the master paused: it is going to shake hands again
	jsr count_timeout
	jmp slave_sync
@data:
	cmp seq
	bne slave_error
	jsr count_byte
	jsr error_byte
	jsr fcl_slave_exchange
	bcc @status
	jsr count_timeout
	jmp slave_sync
@status:
	sta peer_err
	jsr count_byte
	inc seq
	jmp slave_run

slave_error:
	jsr count_error
	jmp slave_sync

; ---------------------------------------------------------------- helpers
count_byte:
	inc bytes_ok
	bne @done
	inc bytes_ok+1
	bne @done
	inc bytes_ok+2
@done:
	rts

count_error:
	inc errors
	bne @done
	inc errors+1
@done:
	rts

count_timeout:
	inc timeouts
	bne @done
	inc timeouts+1
@done:
	rts

; A = own error count (data errors + timeouts), saturated at 255.
error_byte:
	lda errors+1
	ora timeouts+1
	bne @max
	lda errors
	clc
	adc timeouts
	bcc @done
@max:
	lda #$FF
@done:
	rts

wait_frames:
	lda nmi_count
	clc
	adc #3
@wait:
	cmp nmi_count
	bne @wait
	rts

; ---------------------------------------------------------------- NMI: frame counter, joypads, screen color
nmi:
	pha
	txa
	pha
	inc nmi_count

	lda fcl_out
	ora #1
	sta FCL_OUT_PORT
	and #$FE
	sta FCL_OUT_PORT
	ldx #8
@pads:
	lda $4016
	lsr a
	rol pad1
	lda $4017
	lsr a
	rol pad2
	dex
	bne @pads

	ldx role
	lda state
	cmp #3
	bne @color
	ldx #0
@color:
	lda colors,x
	bit pad1               ; A held: lighter shade
	bpl @write
	clc
	adc #$10
@write:
	tax
	bit $2002
	lda #$3F
	sta $2006
	lda #$00
	sta $2006
	stx $2007
	sta $2006
	sta $2006
	sta $2005
	sta $2005

	pla
	tax
	pla
irq:
	rti

colors:
	.byte $00, $12, $16, $1A

.bss
error_byte_cache: .res 1

.segment "VECTORS"
	.word nmi, reset, irq
